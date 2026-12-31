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
    public void TwoCratersThatTouchGrowTogetherAndOthersStayApart()
    {
        var field = new GroundMarkField();
        field.Add(Crater(100, 100));
        field.Add(Crater(105, 100));
        GroundMark both = Assert.Single(Assert.Single(field.Capture().Chunks).Marks.ToArray());
        Assert.True(both.IsDouble);
        Assert.Equal((new Vector3(102.5f, 0, 100), new Vector2(2.5f, 0), 5f), (both.Position, both.Twin, both.RadiusMeters));
        // A third hit on one of the bowls stays there, one beside them is a crater of its own.
        field.Add(Crater(104.5f, 101));
        Assert.Single(field.Capture().Chunks[0].Marks.ToArray());
        field.Add(Crater(102, 109));
        field.Add(Crater(112, 100, radius: 2));
        Assert.Equal(3, field.Capture().Count);

        Span<GroundMark> near = stackalloc GroundMark[8];
        // Wheels feel two bowls and not one between them.
        Assert.Equal(2, field.FindCraters(new(102.5f, 100), .1f, near));
        Assert.Equal([100f, 105f], new[] { near[0].Position.X, near[1].Position.X }.Order());
    }

    [Fact]
    public void NeighborsDoNotRepeatTheirShape()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 20; i++) field.Add(Crater(20 + i % 5 * 12, 20 + i / 5 * 12) with { Variant = 3 });
        GroundMark[] marks = field.Capture().Chunks[0].Marks.ToArray();
        Assert.Equal(20, marks.Length);
        Assert.InRange(marks.Select(static mark => mark.Variant).Distinct().Count(), 4, GroundMark.CraterVariants);
        foreach (GroundMark mark in marks)
            Assert.InRange(marks.Count(other => other.Variant == mark.Variant && Vector3.Distance(other.Position, mark.Position) is > 0 and < 13), 0, 1);
        // The picture gets the shape, the water and the distance of the bowls in one number.
        Assert.Equal(3 + 8 * 7 + 64 * 8, GroundMarkSubmission.CraterLook(3, 1, .25f));
    }

    [Fact]
    public void ThingsLyingAroundNeverPushOutCraters()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 40; i++) field.Add(Crater(5 + i % 8 * 24, 5 + i / 8 * 24));
        for (int i = 0; i < 60; i++) field.Add(new(GroundMarkKind.Litter, new(200 + i % 8 * 6, 0, 10 + i / 8 * 6), Vector3.UnitY, 2, .5f));
        GroundMark[] marks = field.Capture().Chunks[0].Marks.ToArray();
        Assert.Equal(GroundMarkField.MaximumLitterPerChunk, marks.Count(static mark => mark.Kind == GroundMarkKind.Litter));
        Assert.Equal(40, marks.Count(static mark => mark.Kind == GroundMarkKind.Crater));
        // The oldest things go first.
        Assert.DoesNotContain(marks, static mark => mark.Position == new Vector3(200, 0, 10));
    }

    [Fact]
    public void LitterIsShownAsAFixedNumberOfModelsAroundTheCamera()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 400; i++)
            field.Add(new(GroundMarkKind.Litter, new(i % 20 * 50, 3, i / 20 * 50), Vector3.Normalize(new(.2f, 1, 0)), 2, .5f) { Variant = (byte)(i % GroundMark.LitterVariants) });
        var litter = new BattleLitter();
        GroundMarkSnapshot marks = field.Capture();
        litter.Prepare(marks, new(500, 0, 500));
        RenderInstance[] parts = litter.Parts;
        Assert.InRange(parts.Length, 40, BattleLitter.MaximumParts);
        Assert.Equal(parts.Length, parts.Select(static part => part.Entity).Distinct().Count());
        Assert.All(parts, static part => Assert.InRange(Vector3.Distance(part.Transform.Position, new(496, 3, 496)), 0, BattleLitter.ReachMeters));
        Assert.Equal(GroundMark.LitterVariants, parts.Select(static part => part.Decoration.MeshAssetId).Distinct().Count());
        // It lies along the slope.
        Assert.All(parts, static part => Assert.True(Vector3.Dot(Vector3.Transform(Vector3.UnitY, part.Transform.Rotation), Vector3.Normalize(new(.2f, 1, 0))) > .999f));
        litter.Prepare(marks, new(505, 0, 505));
        Assert.Same(parts, litter.Parts);
        litter.Prepare(GroundMarkSnapshot.Empty, new(505, 0, 505));
        Assert.Empty(litter.Parts);
        // Craters and burnt ground are painted, things are not.
        var submission = new GroundMarkSubmission(128, 1, null);
        submission.Prepare(marks, new RtsCamera(new() { InitialTarget = new(500, 0, 500), InitialDistance = 150 }), 640, 360);
        Assert.Equal(0, submission.Marks.Length);
    }

    [Fact]
    public void ANearlyFullChunkFadesTheWeakestMarksInsteadOfDroppingThem()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 6; i++) field.Add(Crater(250, 10 + i * 8, radius: 1));
        for (int i = 0; i < 218; i++) field.Add(new(GroundMarkKind.Scorch, new(5 + i % 15 * 16, 0, 5 + i / 15 * 16), Vector3.UnitY, 5, .9f));
        Assert.Equal(GroundMarkField.FadingMarksPerChunk, field.Capture().Count);
        Assert.All(Marks(), static mark => Assert.Equal(.9f, mark.Strength));
        Dictionary<Vector3, float> last = Strengths();
        for (int i = 0; i < 40; i++)
        {
            field.Add(Crater(243 - i * 4, 250, radius: .5f) with { Kind = GroundMarkKind.Scorch, Strength = 1 });
            // Eight steps take a mark away, so nothing disappears at once.
            Dictionary<Vector3, float> now = Strengths();
            foreach ((Vector3 place, float strength) in last) Assert.InRange(strength - now.GetValueOrDefault(place), 0, .13f);
            last = now;
        }
        Assert.InRange(last.Count, GroundMarkField.FadingMarksPerChunk, GroundMarkField.MaximumMarksPerChunk);
        // Large marks in front keep their strength.
        Assert.True(Marks().Count(static mark => mark.RadiusMeters == 5 && mark.Strength == .9f) > 200);
        for (int i = 0; i < 4_000; i++) field.Add(Crater(i * 37 % 256, i * 61 % 251, radius: 3 + i % 3, strength: .7f));
        Assert.InRange(Marks().Length, 200, GroundMarkField.MaximumMarksPerChunk);
        Dictionary<Vector3, float> Strengths() => Marks().ToDictionary(static mark => mark.Position, static mark => mark.Strength);
        GroundMark[] Marks() => field.Capture().Chunks[0].Marks.ToArray();
    }

    [Fact]
    public void TheFirstShellsOfALongMatchAreStillVisibleAtItsEnd()
    {
        var field = new GroundMarkField();
        for (int i = 0; i < 12; i++) field.Add(Crater(20 + i * 20, 60, strength: .95f));
        // Half an hour with a hit of a tank gun every second, all over the same chunk.
        var random = new Random(7);
        for (int second = 0; second < 1_800; second++)
            field.Add(new(GroundMarkKind.Scorch, new(random.NextSingle() * 255, 0, random.NextSingle() * 255), Vector3.UnitY, 2.2f, .7f));
        Assert.Equal(12, field.Capture().Chunks[0].Marks.ToArray().Count(static mark => mark.Kind == GroundMarkKind.Crater && mark.Strength >= .95f));
        Assert.InRange(field.Capture().Count, 200, GroundMarkField.MaximumMarksPerChunk);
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
