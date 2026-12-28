using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GroundMarkTests
{
    [Fact]
    public void WaterOnlyChunksAreEmptyAndMixedChunksKeepTheirDryMarksAcrossUpdates()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        var original = map.CreateTerrain(map.Battlefield);
        MapWater river = MapWater.Create(map.Battlefield, original)!;
        var profile = AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original);
        var ground = new ParticleGround(river.Ground, profile, SceneLightingSettings.Default);
        var submission = new GroundMarkSubmission(128, 1, ground);
        var field = new GroundMarkField();
        Assert.True(ground.IsWater(new(1024, 0, 1300)));
        Assert.False(ground.IsWater(new(1080, 0, 1300)));
        field.Add(Crater(1024, 1300));
        var camera = new RtsCamera(new() { InitialTarget = new(1052, river.Level(1300), 1300), InitialDistance = 150 });
        GroundMarkSnapshot waterOnly = field.Capture();
        for (int repeat = 0; repeat < 2; repeat++)
        {
            submission.Prepare(waterOnly, camera, 640, 360);
            Assert.Empty(submission.Marks.ToArray());
        }
        field.Add(Crater(1080, 1300));
        GroundMarkSnapshot mixed = field.Capture();
        Assert.Single(mixed.Chunks); // Both marks occupy the same original chunk.
        submission.Prepare(mixed, camera, 640, 360);
        GraphicsParticle dry = Assert.Single(submission.Marks.ToArray());
        Assert.Equal(1080, dry.OriginAge.X);
        submission.Prepare(mixed, camera, 640, 360);
        Assert.Equal(dry, Assert.Single(submission.Marks.ToArray()));
        field.Reset(); submission.Prepare(field.Capture(), camera, 640, 360);
        Assert.Empty(submission.Marks.ToArray());
        submission.Prepare(waterOnly, camera, 640, 360);
        Assert.Empty(submission.Marks.ToArray());
    }
    private static GroundMark Crater(float x, float z, float radius = 5, float strength = .9f) =>
        new(GroundMarkKind.Crater, new(x, 0, z), Vector3.UnitY, radius, strength);

    [Fact]
    public void RepeatedHitsOnOneSpotMergeIntoOneBoundedCrater()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 100; i++) field.Add(Crater(10 + i % 3 * .5f, 10));
        GroundMark merged = Assert.Single(Assert.Single(field.Capture().Chunks).Marks.ToArray());
        Assert.InRange(merged.RadiusMeters, 6, 8);
        Assert.Equal(1, merged.Strength);

        // Burnt ground and a crater in the same place are two different traces.
        field.Add(Crater(10, 10) with { Kind = GroundMarkKind.Scorch });
        Assert.Equal(2, field.Capture().Count);
    }

    [Fact]
    public void FullChunkDropsTheWeakestMarkAndKeepsItsSize()
    {
        var field = new GroundMarkField();
        field.Add(Crater(250, 250, radius: 1));
        for (int i = 0; i < 63; i++) field.Add(Crater(5 + i % 8 * 24, 5 + i / 8 * 24));
        Assert.Equal(GroundMarkField.MaximumMarksPerChunk, field.Capture().Count);
        field.Add(Crater(230, 100));
        GroundMark[] marks = field.Capture().Chunks[0].Marks.ToArray();
        Assert.Equal(GroundMarkField.MaximumMarksPerChunk, marks.Length);
        Assert.DoesNotContain(marks, x => x.RadiusMeters == 1);
        Assert.Contains(marks, x => x.Position.X == 230);
        // All others are equal now, so the oldest goes next.
        field.Add(Crater(230, 130));
        Assert.DoesNotContain(field.Capture().Chunks[0].Marks.ToArray(), x => x.Position == new Vector3(5, 0, 5));
    }

    [Fact]
    public void SnapshotsShareUnchangedChunksAndStayImmutable()
    {
        var field = new GroundMarkField();
        field.Add(Crater(10, 10));
        field.Add(Crater(600, 10));
        GroundMarkSnapshot first = field.Capture();
        Assert.Same(first, field.Capture());
        field.Add(Crater(60, 60));
        GroundMarkSnapshot second = field.Capture();
        Assert.Equal(1, first.Chunks[0].Marks.Length);
        Assert.Equal(2, second.Chunks[0].Marks.Length);
        Assert.Same(first.Chunks[1], second.Chunks[1]);
        field.Reset();
        Assert.Equal(0, field.Capture().Count);
    }

    [Fact]
    public void InvalidFootprintsAreRejected()
    {
        var field = new GroundMarkField();
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Crater(float.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Crater(0, 0, radius: 17)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Crater(0, 0, strength: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Add(Crater(0, 0) with { Normal = Vector3.UnitX }));
    }

    [Fact]
    public void MainBattleAreaIsStillMarkedAfterALongMatch()
    {
        var terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        GroundMarkSnapshot marks = EffectReferenceScene.CreateLongBattle(terrain, new(1536, 0, 1536)).Capture();
        Assert.InRange(marks.Count, 200, marks.Chunks.Count * GroundMarkField.MaximumMarksPerChunk);
        var submission = new GroundMarkSubmission(2048, 1, null);
        foreach (float distance in new[] { 120f, 420, 1000 })
        {
            submission.Prepare(marks, new RtsCamera(new() { InitialTarget = new(1536, 0, 1536), InitialDistance = distance, MaximumDistance = 2000 }), 1920, 1080);
            Assert.InRange(submission.Marks.Length, 10, 2048);
            foreach (GraphicsParticle mark in submission.Marks) mark.Validate();
        }
    }

    [Fact]
    public void MarksOutsideThePictureOrTheBudgetAreNotDrawn()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 40; i++) field.Add(Crater(10 + i % 8 * 12, 10 + i / 8 * 12));
        var camera = new RtsCamera(new() { InitialTarget = new(50, 0, 35), InitialDistance = 120, MaximumDistance = 2000 });
        var limited = new GroundMarkSubmission(8, 1, null);
        limited.Prepare(field.Capture(), camera, 1280, 720);
        Assert.Equal(8, limited.Marks.Length);
        var covered = new GroundMarkSubmission(2048, .02f, null);
        covered.Prepare(field.Capture(), camera, 1280, 720);
        Assert.InRange(covered.Marks.Length, 1, 39);
        var away = new RtsCamera(new() { InitialTarget = new(5000, 0, 5000), InitialDistance = 120, MaximumDistance = 2000 });
        limited.Prepare(field.Capture(), away, 1280, 720);
        Assert.Equal(0, limited.Marks.Length);
        limited.Prepare(null, camera, 1280, 720);
        Assert.Equal(0, limited.Marks.Length);
    }
}
