using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Platform;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SmokeScreenPresentationTests
{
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
            float radius = step % 8;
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
