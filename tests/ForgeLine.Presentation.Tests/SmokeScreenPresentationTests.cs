using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.Tests.EffectSubmission;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class SmokeScreenPresentationTests
{
    [Fact]
    public void LowAdmitsEverySightCircleBeforeSpendingTheCapacityOnPuffs()
    {
        var clouds = Enumerable.Range(0, SmokeScreenSet.MaximumClouds).Select(index =>
            Cloud(index, new(index % 8 * 8 - 28, 0, index / 8 * 8 - 28)) with
                { Transform = new(new(index % 8 * 8 - 28, 0, index / 8 * 8 - 28), Quaternion.Identity, Vector3.One) }).ToArray();
        var submission = ParticleEffectSubmissionTests.Create(ParticleQuality.Low);
        submission.Prepare(ParticleWorld(clouds), new(new() { InitialDistance = 420, MaximumDistance = 1000 }), 1280, 720, .1, false);
        Assert.Equal(SmokeScreenSet.MaximumClouds, submission.Particles.ToArray().Count(particle => particle.Shape.Z == (float)ParticleVisualKind.SmokeBase));
        Assert.Equal(0, submission.Diagnostics.FallbackEffects);
        Assert.InRange(submission.Particles.Length, SmokeScreenSet.MaximumClouds, new ParticleSettings(ParticleQuality.Low).Capacity);
    }

    [Theory]
    [InlineData(-30f, 10f)]
    [InlineData(-50f, 10f)]
    [InlineData(-30f, 3.5f)]
    [InlineData(-50f, 3.5f)]
    public void RenderedSmokeCoversTheSightCircleAtShallowAndTacticalAngles(float pitchDegrees, float radius)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Smoke Radius", 640, 360));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        Vector3 center = new(128, 0, 128);
        var camera = new RtsCamera(new() { InitialTarget = center, InitialDistance = 40,
            InitialPitchRadians = pitchDegrees * MathF.PI / 180 });
        using var terrain = new TerrainRenderer(graphics, TerrainResidency.TerrainPreparationTests.FlatWorld(0))
            { DebugChunksEnabled = false };
        using var particles = new GpuParticleRenderer(graphics, 32);
        var submission = ParticleEffectSubmissionTests.Create();
        var world = ParticleWorld([Cloud(0, center) with { Transform = new(center, Quaternion.Identity, new(radius)) }]);
        CameraMatrices matrices = camera.GetMatrices(640, 360);
        Matrix4x4.Invert(matrices.View, out var inverse);
        terrain.Prepare(camera, 640, 360);
        byte[] empty = Capture(false);
        for (int phase = 0; phase < 4; phase++)
        {
            for (int frame = 0; frame < 13; frame++) submission.Prepare(world, camera, 640, 360, .1, false);
            byte[] smoke = Capture(true);
            for (int direction = 0; direction < 24; direction++)
            {
                float angle = direction * MathF.Tau / 24;
                Vector3 point = center + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (radius - 1);
                Vector4 screen = Vector4.Transform(new Vector4(point, 1), matrices.ViewProjection);
                int x = (int)((screen.X / screen.W * .5f + .5f) * 640);
                int y = (int)((.5f - screen.Y / screen.W * .5f) * 360);
                int pixel = (y * 640 + x) * 4;
                int difference = Math.Abs(smoke[pixel] - empty[pixel]) + Math.Abs(smoke[pixel + 1] - empty[pixel + 1]) +
                    Math.Abs(smoke[pixel + 2] - empty[pixel + 2]);
                Assert.True(difference > 3, $"Smoke misses its sight circle at pitch {pitchDegrees}, phase {phase}, direction {direction}.");
            }
        }

        byte[] Capture(bool visible) => graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
        {
            terrain.Render(context, camera);
            if (visible) particles.Render(context, submission.Particles, matrices.ViewProjection,
                new(inverse.M11, inverse.M12, inverse.M13), new(inverse.M21, inverse.M22, inverse.M23),
                -matrices.Projection.M33, matrices.Projection.M43, 1, false, false, camera.Position, Vector3.UnitY);
            context.BeginPass(GraphicsFramePass.Overlay);
        });
    }

    [Fact]
    public void LargeSmokeScreensRetainTheMeshFallbackWithinTheGpuRadiusBound()
    {
        var source = Cloud(0, Vector3.Zero) with { Transform = new(Vector3.Zero, Quaternion.Identity, new(48)) };
        var submission = ParticleEffectSubmissionTests.Create();
        submission.Prepare(ParticleWorld([source]), new(new() { InitialDistance = 120 }), 1280, 720, .1, false);
        Assert.False(submission.Replaces(source));
        Assert.Empty(submission.Particles.ToArray());
        Assert.Equal(1, submission.Diagnostics.FallbackEffects);
    }

    [Theory]
    [InlineData(ParticleQuality.Low)]
    [InlineData(ParticleQuality.Medium)]
    [InlineData(ParticleQuality.High)]
    public void SmokePuffsStayWithinOneMeterOfTheSightCircleThroughoutTheirCycle(ParticleQuality quality)
    {
        const float radius = 10;
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        var submission = ParticleEffectSubmissionTests.Create(quality);
        var world = ParticleWorld([Cloud(0, Vector3.Zero)]);
        for (int step = 0; step < 51; step++)
        {
            submission.Prepare(world, camera, 1280, 720, .1, false);
            GraphicsParticle[] puffs = submission.Particles.ToArray().Where(puff => puff.Shape.Z == (float)ParticleVisualKind.SmokeScreen).ToArray();
            Assert.Equal(22, puffs.Length);
            foreach (var puff in puffs)
            {
                float age = puff.OriginAge.W;
                Vector2 wind = Vector2.Normalize(new(3.2f, 1.4f)) * MathF.Min(age, 3) * .1f;
                Vector2 center = new(puff.OriginAge.X + puff.VelocityLife.X * age + wind.X,
                    puff.OriginAge.Z + puff.VelocityLife.Z * age + wind.Y);
                Assert.InRange(center.Length() + puff.Shape.X, 0, radius + 1);
                Assert.Equal((float)ParticleVisualKind.SmokeScreen, puff.Shape.Z);
            }
        }
    }

    [Fact]
    public void TheDrawnCloudAndItsEdgeFollowTheSimulatedRadius()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 near = entities.GetComponent<WorldTransform>(match.GetBase(new PlayerId(1)).StartingUnits[0]).Position + new Vector3(20, 0, 0);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        SimulationTick start = match.Simulation.CurrentTick.Next();
        var cloud = new SmokeCloud(near, 10, start, new(start.Value + 400));
        entities.AddComponent(entities.CreateEntity(), cloud);
        // Nobody on this side sees the far corner, so its smoke is not published.
        entities.AddComponent(entities.CreateEntity(), cloud with { Center = new(3000, 0, 2900) });

        for (int step = 0; step < 3; step++)
        {
            match.Simulation.RunTicks(15, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            RenderInstance drawn = Assert.Single(snapshot.Instances.ToArray(), instance => instance.VfxFeature.Kind == VfxEffectKind.SmokeScreen);
            float radius = cloud.RadiusAt(match.Simulation.CurrentTick);
            Assert.Equal(new Vector3(radius), drawn.Transform.Scale);
            Assert.Equal((near.X, near.Z), (drawn.Transform.Position.X, drawn.Transform.Position.Z));

            var draw = new DebugDraw { Enabled = true };
            Assert.Equal(1, SmokeScreenOverlay.Draw(draw, match.Terrain, snapshot));
            Assert.All(draw.Lines.ToArray(), line => Assert.InRange(Flat(line.Start - near).Length(), radius - .01f, radius + .01f));
        }
    }

    [Fact]
    public void PuffsFillTheRadiusEvenlyAndStartInsideIt()
    {
        const int count = 22;
        Vector2[] offsets = [.. Enumerable.Range(0, count).Select(puff => Flat(ParticleLayer.PuffOffset(puff, count, 10)))];
        float puffRadius = 10 * ParticleLayer.PuffShare;
        Assert.All(offsets, offset => Assert.InRange(offset.Length() + puffRadius, 0, 10.01f));
        for (int step = 0; step < 360; step++)
        {
            float radius = step % 10;
            Vector2 point = radius * new Vector2(MathF.Cos(step * .0175f), MathF.Sin(step * .0175f));
            Assert.True(offsets.Min(offset => Vector2.Distance(offset, point)) <= puffRadius, $"No puff covers {point}.");
        }
    }

    [Theory]
    [InlineData(ParticleQuality.Disabled)]
    [InlineData(ParticleQuality.Low)]
    [InlineData(ParticleQuality.Medium)]
    [InlineData(ParticleQuality.High)]
    public void NoCloudIsMissingAtAnyParticleQuality(ParticleQuality quality)
    {
        var instances = new RenderInstance[SmokeScreenSet.MaximumClouds];
        for (int index = 0; index < instances.Length; index++)
            instances[index] = Cloud(index, new(index % 8 * 8 - 28, 0, index / 8 * 8 - 28));
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = default, InitialDistance = 90 });
        var submission = new ParticleEffectSubmission(new ParticleSettings(quality),
            Enumerable.Repeat(true, ParticleEffectDefinitions.All.Length).ToArray());
        var world = ParticleWorld(instances);
        submission.Prepare(world, camera, 1600, 900, .05, false);

        int byParticles = instances.Count(instance => submission.Replaces(instance));
        // The others are drawn as meshes.
        Assert.Equal(instances.Length, byParticles + submission.Diagnostics.FallbackEffects);
        Assert.Equal(quality == ParticleQuality.Disabled, byParticles == 0);
        Assert.True(submission.Particles.Length <= new ParticleSettings(quality).Capacity);
    }

    [Fact]
    public void TheSightPreviewIncludesSmoke()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        var preview = new SightPreview(match.Terrain, TacticalAreaSet.Empty);
        Vector3 source = match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(new PlayerId(1)).StartingUnits[0]).Position;
        Vector3 ground = Enumerable.Range(0, 32).Select(step => source + 60 * new Vector3(MathF.Cos(step * .2f), 0, MathF.Sin(step * .2f)))
            .First(point => preview.Evaluate(source, point, 200, 0) == SightPreviewCell.SightOnly);

        preview.SetSmoke(ParticleWorld([Cloud(1, Vector3.Lerp(source, ground, .5f))]).CurrentSnapshot);
        Assert.Equal(SightPreviewCell.Blocked, preview.Evaluate(source, ground, 200, 0));
        preview.SetSmoke(ParticleWorld([], tick: 9).CurrentSnapshot);
        Assert.Equal(SightPreviewCell.SightOnly, preview.Evaluate(source, ground, 200, 0));
    }

    private static RenderInstance Cloud(int index, Vector3 position) => new(new((uint)index + 1, 1),
        new(position, Quaternion.Identity, new(10)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
        VfxFeature: new(VfxEffectKind.SmokeScreen, (ulong)index + 1, 1, true));

    private static RenderWorld ParticleWorld(RenderInstance[] clouds, ulong tick = 1)
    {
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new PresentationSnapshot(new(tick), TimeSpan.FromSeconds(.05), 0, clouds, sessionId: new(1)));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        return world;
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
