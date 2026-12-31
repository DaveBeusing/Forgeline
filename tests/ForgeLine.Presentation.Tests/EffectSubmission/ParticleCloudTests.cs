using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

public sealed class ParticleCloudTests
{
    private static readonly TerrainWorld Terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
    private static readonly ParticleGround Ground = new(Terrain, TerrainPresentationProfile.CreateCentralDivide(), SceneLightingSettings.Default);
    private static readonly Vector3 Place = new(1536, GroundHeight(1536, 1536) + 1, 1536);

    [Fact]
    public void GraphicsCardAndProcessorCreateTheSameParticles()
    {
        Assert.Equal(ParticleBatch.SizeInBytes, Unsafe.SizeOf<ParticleBatch>());
        Assert.Equal(GraphicsParticle.SizeInBytes, Unsafe.SizeOf<GraphicsParticle>());
        using var stage = new Stage();
        using var clouds = new ParticleClouds(stage.Graphics, 65_536, Ground.Heights) { OnCard = true };
        VfxEffectKind[] kinds = [.. VfxPresentationCatalog.All.Select(static source => source.Kind)];
        var compared = new HashSet<float>();
        foreach ((bool continuous, float distance) in ((bool, float)[])[(false, 60), (true, 60), (false, 25)])
        {
            // One picture for every effect, so that none is left out for a lack of space.
            foreach (VfxEffectKind[] some in kinds.Chunk(6))
            {
                ParticleEffectSubmission effects = Submission(ParticleQuality.High);
                RenderInstance[] sources = [.. some.Select((kind, i) => ParticleEffectSubmissionTests.Effect((uint)i + 1, kind, continuous, Place + new Vector3(i * 3 - 8, 0, 0)) with
                {
                    Transform = new(Place + new Vector3(i * 3 - 8, 0, 0), Quaternion.CreateFromYawPitchRoll(i, .2f, 0), VfxPresentationCatalog.Get(kind).BaseScale),
                    VfxFeature = new(kind, (ulong)i + 1, 1, continuous) { SourceVelocity = new(6, 0, 2) }
                })];
                var world = ParticleEffectSubmissionTests.World(sources);
                foreach (float seconds in (float[])[.053f, .097f, .097f, .097f, .097f, .097f])
                {
                    effects.Prepare(world, Camera(distance), 1280, 720, seconds, false);
                    if (effects.ParticleCount == 0) continue;
                    GraphicsParticle[] expected = effects.Particles.ToArray();
                    GraphicsParticle[] actual = [.. stage.Run(clouds, context => clouds.Create(context, effects)).Where(static particle => particle.Shape.X > 0)];
                    Assert.Equal(expected.Length, actual.Length);
                    for (int i = 0; i < expected.Length; i++)
                    {
                        compared.Add(expected[i].Shape.Z);
                        AssertClose(expected[i].OriginAge, actual[i].OriginAge, .02f);
                        AssertClose(expected[i].VelocityLife, actual[i].VelocityLife, .02f);
                        AssertClose(expected[i].Color, actual[i].Color, .0001f);
                        // A bounce on uneven ground may end a moment apart, which turns a cartridge case a little further.
                        AssertClose(expected[i].Shape, actual[i].Shape, .1f);
                    }
                }
            }
        }
        // The discs of rotors belong to the aircraft and not to an effect, see RotorDiscs.
        foreach (ParticleVisualKind visual in Enum.GetValues<ParticleVisualKind>().Where(static visual => visual is not (ParticleVisualKind.Explosion or ParticleVisualKind.RotorDisc)))
            Assert.Contains((float)visual, compared);
        Assert.Contains(compared, static kind => kind >= ParticlePicture.SheetKind);
    }

    [Fact]
    public void BothCreateTheSameFewerAndLargerClouds()
    {
        using var stage = new Stage();
        using var clouds = new ParticleClouds(stage.Graphics, 65_536, Ground.Heights) { OnCard = true };
        ParticleEffectSubmission effects = Submission(ParticleQuality.Low);
        var world = ParticleEffectSubmissionTests.World([.. Enumerable.Range(0, 40).Select(i =>
            ParticleEffectSubmissionTests.Effect((uint)i + 1, VfxEffectKind.ExplosionBuilding, false, Place + new Vector3(i % 8 * 4 - 14, 0, i / 8 * 4 - 8)))]);
        for (int i = 0; i < 16; i++) effects.Prepare(world, Camera(60), 1280, 720, .1, false);
        Assert.InRange(effects.Diagnostics.SmokeShare, .01f, .9f);
        GraphicsParticle[] expected = effects.Particles.ToArray();
        GraphicsParticle[] actual = [.. stage.Run(clouds, context => clouds.Create(context, effects)).Where(static particle => particle.Shape.X > 0)];
        Assert.Equal(expected.Length, actual.Length);
        Assert.Contains(actual, static particle => particle.Color.W >= 2);
        for (int i = 0; i < expected.Length; i++)
        {
            AssertClose(expected[i].OriginAge, actual[i].OriginAge, .02f);
            // The number of particles that one stands for comes in steps of 1/64.
            AssertClose(expected[i].Color, actual[i].Color, expected[i].Color.W < 2 ? .0001f : 1.01f);
            AssertClose(expected[i].Shape, actual[i].Shape, .1f);
        }
    }

    [Fact]
    public void SplintersFlyLandAndLieStill()
    {
        foreach (VfxEffectKind kind in (VfxEffectKind[])[VfxEffectKind.ExplosionMedium, VfxEffectKind.EjectedCasing, VfxEffectKind.ImpactBrick, VfxEffectKind.ArmorRicochet])
        {
            ParticleLayer layer = ParticleEffectDefinitions.All[(int)kind].Layers.First(static layer => layer.Lands && layer.Trail == 0);
            var batch = new ParticleBatch
            {
                Origin = Place, Seed = 77, Count = layer.Descriptor.Count, Radius = layer.Descriptor.RadiusMeters, Gravity = layer.Descriptor.Gravity,
                // Long enough for everything to come down.
                Life = 6, Speed = layer.Descriptor.SpeedMetersPerSecond, Rise = layer.Rise, Drag = layer.Drag, Turn = new(0, 0, 0, 1),
                Kind = (float)layer.Descriptor.Visual, Options = (uint)layer.Launch | ParticleBatch.Lands
            };
            for (int particle = 0; particle < batch.Count; particle++)
            {
                float highest = float.MinValue;
                Vector3 last = batch.Origin;
                for (batch.Elapsed = 0; batch.Elapsed < 6; batch.Elapsed += .02f)
                {
                    Assert.True(ParticleMotion.TryCreate(batch, particle, Ground.Heights, out GraphicsParticle created));
                    Vector3 place = new(created.OriginAge.X, created.OriginAge.Y, created.OriginAge.Z);
                    Assert.True(place.Y >= GroundHeight(place.X, place.Z) - .12f, $"{kind} {particle} at {batch.Elapsed}");
                    // Neither the landing nor the bounce may make it jump.
                    Assert.True(Vector3.Distance(place, last) < .5f, $"{kind} {particle} jumps at {batch.Elapsed}");
                    (highest, last) = (MathF.Max(highest, place.Y), place);
                }
                Assert.True(highest > Place.Y);
                Assert.InRange(last.Y - GroundHeight(last.X, last.Z), -.12f, batch.Radius + .12f);
                batch.Elapsed = 5.5f;
                Assert.True(ParticleMotion.TryCreate(batch, particle, Ground.Heights, out GraphicsParticle earlier));
                Assert.True(Vector3.Distance(new(earlier.OriginAge.X, earlier.OriginAge.Y, earlier.OriginAge.Z), last) < .001f);
                // Without ground, for example outside of a map, it keeps falling.
                Assert.True(ParticleMotion.TryCreate(batch, particle, null, out GraphicsParticle falling));
                Assert.True(falling.OriginAge.Y + falling.VelocityLife.Y * 5.5f + falling.Shape.Y * .5f * 5.5f * 5.5f < last.Y - 20);
            }
        }
    }

    [Fact]
    public void AirSlowsParticlesDownToTheSpeedOfTheWind()
    {
        var batch = new ParticleBatch { Drift = new(3, 0, 1), Drag = 2, Gravity = 0 };
        Vector3 late = (ParticleMotion.Flight(batch, new(20, 0, 0), 8) - ParticleMotion.Flight(batch, new(20, 0, 0), 7.9f)) * 10;
        Assert.True(Vector3.Distance(late, batch.Drift) < .01f);
        // Hardly any resistance is the same as none.
        Vector3 free = ParticleMotion.Flight(batch with { Drag = 0, Gravity = -9.8f }, new(4, 9, 0), 1.5f);
        Assert.True(Vector3.Distance(free, ParticleMotion.Flight(batch with { Drag = .001f, Gravity = -9.8f }, new(4, 9, 0), 1.5f)) < .05f);
    }

    [Fact]
    public void FlashAndCartridgeMoveWithTheVehicleThatFires()
    {
        Vector3 speed = new(12, 0, 0);
        foreach (VfxEffectKind kind in (VfxEffectKind[])[VfxEffectKind.MuzzleTankCannon, VfxEffectKind.EjectedCasing])
        {
            float still = Middle(kind, Vector3.Zero), driving = Middle(kind, speed);
            Assert.InRange(driving - still, speed.X * .1f * .95f, speed.X * .1f * 1.05f);
        }

        static float Middle(VfxEffectKind kind, Vector3 speed)
        {
            ParticleEffectSubmission effects = Submission(ParticleQuality.High);
            RenderInstance effect = ParticleEffectSubmissionTests.Effect(1, kind, position: Place + Vector3.UnitY * 5);
            effect = effect with { VfxFeature = effect.VfxFeature with { SourceVelocity = speed } };
            effects.Prepare(ParticleEffectSubmissionTests.World([effect]), Camera(40), 1280, 720, 0, false);
            effects.Prepare(ParticleEffectSubmissionTests.World([effect]), Camera(40), 1280, 720, .1, false);
            GraphicsParticle[] fast = [.. effects.Particles.ToArray().Where(static particle => particle.Shape.Z is (float)ParticleVisualKind.Muzzle or (float)ParticleVisualKind.Casing)];
            Assert.NotEmpty(fast);
            return fast.Average(static particle => particle.OriginAge.X + particle.VelocityLife.X * particle.OriginAge.W);
        }
    }

    [Fact]
    public void CoveredAreaMatchesTheSizesOfTheSingleParticles()
    {
        foreach (ParticleLayer layer in ParticleEffectDefinitions.All.Where(static definition => definition.Supported).SelectMany(static definition => definition.Layers))
        foreach (bool continuous in (bool[])[false, true])
        for (float elapsed = layer.DelaySeconds + .01f; elapsed < layer.EndSeconds; elapsed += .17f)
        {
            int count = layer.Descriptor.Count;
            if (continuous && layer.Trail > 0) continue;
            (int first, int end) = continuous ? (0, count) : ParticleEffectSubmission.ActiveRange(layer, count, elapsed);
            double expected = 0;
            for (int i = first; i < end; i++)
            {
                float age = continuous ? (elapsed + i * layer.Descriptor.LifetimeSeconds / count) % layer.Descriptor.LifetimeSeconds
                    : elapsed - layer.DelaySeconds - i * layer.StaggerSeconds - (layer.Trail > 0 ? i % layer.Trail * layer.TrailSeconds : 0);
                if (!continuous && layer.Trail == 0) Assert.InRange(age, -.0001f, layer.Descriptor.LifetimeSeconds + .0001f);
                expected += Math.Pow(Size(layer, Math.Clamp(age / layer.Descriptor.LifetimeSeconds, 0, 1)), 2);
            }
            Assert.Equal(expected, layer.CoveredArea(first, end, count, elapsed, continuous), 2);
        }

        static float Size(in ParticleLayer layer, float share) => layer.FillsRadius ? 1 : layer.Clip is not null ? ParticleLayer.PictureShare : layer.Descriptor.Visual switch
        {
            ParticleVisualKind.Smoke or ParticleVisualKind.Dust => 1 + share,
            ParticleVisualKind.Explosion => .5f + 1.5f * share,
            ParticleVisualKind.Debris or ParticleVisualKind.Casing or ParticleVisualKind.GroundShadow or ParticleVisualKind.SmokeBase => 1,
            _ => 1 - share * .3f
        };
    }

    [Theory]
    [InlineData(ParticleQuality.Low, 16_384)]
    [InlineData(ParticleQuality.Medium, 65_536)]
    [InlineData(ParticleQuality.High, 131_072)]
    [InlineData(ParticleQuality.Ultra, 262_144)]
    public void EveryQualityFillsItsLimit(ParticleQuality quality, int expected)
    {
        var settings = new ParticleSettings(quality);
        Assert.Equal(expected, settings.Capacity);
        using var stage = new Stage();
        using var clouds = new ParticleClouds(stage.Graphics, settings.Capacity, Ground.Heights) { OnCard = true };
        var batches = new ParticleBatch[settings.Capacity / 32];
        for (int i = 0; i < batches.Length; i++)
            batches[i] = new() { Origin = Place, Elapsed = .5f, Life = 2, Count = 32, Start = i * 32, Seed = (uint)i, Radius = 1 + i, Speed = 4, Options = (uint)ParticleLaunch.Burst };
        GraphicsParticle[] particles = stage.Run(clouds, context => clouds.Create(context, batches, settings.Capacity));
        Assert.Equal(expected, particles.Length);
        // Every particle belongs to the batch that covers its place, up to the very last one.
        for (int i = 0; i < particles.Length; i += i < 256 ? 1 : 97) Assert.Equal(1 + i / 32, particles[i].Shape.X);
        Assert.Equal(batches.Length, particles[^1].Shape.X);
        Assert.Equal(32, particles.AsSpan(^32).ToArray().Select(static particle => particle.VelocityLife).Distinct().Count());
    }

    [Fact]
    public void PicturesRepeatAndDoNotDependOnWhoCreatesTheParticles()
    {
        using var stage = new Stage(320, 240);
        using RuntimeAssets assets = new();
        using var particles = new ParticleVfxRenderer(stage.Graphics, assets.Catalog, new(ParticleQuality.High), terrain: Terrain, terrainMaterials: TerrainPresentationProfile.CreateCentralDivide());
        RenderWorld world = ParticleEffectSubmissionTests.World([ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.MuzzleTankCannon, position: Place + Vector3.UnitY * 3),
            ParticleEffectSubmissionTests.Effect(2, VfxEffectKind.PersistentDust, true, Place + Vector3.UnitX * 5), ParticleEffectSubmissionTests.Effect(3, VfxEffectKind.ImpactBrick, position: Place - Vector3.UnitX * 5)]);
        RtsCamera camera = Camera(30);
        particles.Prepare(world, camera, 320, 240, 0);
        particles.Prepare(world, camera, 320, 240, .1);
        byte[] processor = Capture(false), card = Capture(true);
        Assert.Equal(card, Capture(true));
        int visible = 0, different = 0;
        for (int i = 0; i < card.Length; i++)
        {
            if (i % 4 != 3 && Math.Abs(processor[i] - processor[i % 4]) > 8) visible++;
            if (Math.Abs(processor[i] - card[i]) > 2) different++;
        }
        Assert.True(visible > 500, $"visible {visible}");
        Assert.True(different <= 12, $"different {different}");

        byte[] Capture(bool onCard)
        {
            particles.Clouds!.OnCard = onCard;
            return stage.Graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => { particles.Render(context, camera); context.BeginPass(GraphicsFramePass.Overlay); });
        }
    }

    private static ParticleEffectSubmission Submission(ParticleQuality quality) => new(new(quality),
        Enumerable.Repeat(true, ParticleEffectDefinitions.All.Length).ToArray(), Ground, SceneLightingSettings.Default.DirectionToLight);

    private static RtsCamera Camera(float distance) => new(new() { InitialTarget = Place, InitialDistance = distance });

    private static float GroundHeight(float x, float z)
    {
        Assert.True(Terrain.TrySampleHeight(x, z, out float height));
        return height;
    }

    private static void AssertClose(Vector4 expected, Vector4 actual, float tolerance) =>
        Assert.True(Vector4.Distance(expected, actual) <= tolerance, $"expected {expected}, but was {actual}");

    private sealed class RuntimeAssets : IDisposable
    {
        private readonly ParticleVfxRendererTests _owner = new();
        internal ForgeLine.Assets.RuntimeAssetCatalog Catalog => _owner.Catalog;
        public void Dispose() => _owner.Dispose();
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly IWindow _window;
        internal IGraphicsDevice Graphics { get; }

        internal Stage(int width = 64, int height = 64)
        {
            _window = _platform.CreateWindow(new("FORGELINE Particle Clouds", width, height));
            Graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            Graphics.ConfigureSceneOutput(new(true, 1.15f, true));
        }

        internal GraphicsParticle[] Run(ParticleClouds clouds, Func<IGraphicsCommandContext, GraphicsParticleCloud> create)
        {
            GraphicsParticleCloud cloud = default;
            IGraphicsBuffer? copy = null;
            Graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                cloud = create(context);
                Assert.Same(clouds.Particles, cloud.Buffer);
                copy = Graphics.CreateBuffer(new((ulong)cloud.Count * GraphicsParticle.SizeInBytes, GraphicsBufferMemory.Readback));
                context.CopyBuffer(cloud.Buffer!, copy, cloud.Count * GraphicsParticle.SizeInBytes, cloud.OffsetInBytes);
            });
            Graphics.WaitForIdle();
            var particles = new GraphicsParticle[cloud.Count];
            copy!.GetData(particles.AsSpan());
            copy.Dispose();
            return particles;
        }

        public void Dispose() { Graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
