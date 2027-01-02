using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class BattleTheatreTests
{
    private static readonly AxisAlignedBounds Map = new(Vector3.Zero, new(4_096, 100, 4_096));
    private static readonly Vector3[] Stops = [new(2_000, 20, 2_200), new(3_500, 30, 2_700), new(1_000, 30, 1_500)];

    [Fact]
    public void BothArmiesAndTheIndustryStandInTheAnnouncedStrengthAndTheBattleIsRepeatable()
    {
        using BattleTheatre theatre = BattleTheatreMap.Create(null, token: TestContext.Current.CancellationToken);
        VisualReferenceScene scene = theatre.Freeze();
        RenderInstance[] all = scene.Snapshot.Instances.ToArray();
        Vector3[] fronts = [.. theatre.Fronts];

        Assert.Equal(5, fronts.Length);
        Assert.Equal(fronts, scene.CameraStops);
        Assert.Equal(4_096, scene.Map!.Terrain.WorldBounds.Maximum.X);
        foreach (Vector3 front in fronts)
        {
            RenderInstance[] near = [.. all.Where(x => Flat(x.Transform.Position, front) < 480)];
            RenderInstance[] units = [.. near.Where(x => x.UnitFeature.IsSpecified && !x.UnitFeature.IsWreck)];
            Assert.Equal(120, units.Count(x => x.UnitFeature.Unit == UnitIds.RifleSquad || x.UnitFeature.Unit == UnitIds.CombatEngineer));
            Assert.Equal(200, units.Length);
            Assert.Equal(100, units.Count(x => x.Selectable.Owner == new PlayerId(1)));
            Assert.Equal(60, near.Count(x => x.VfxFeature.IsSpecified));
            Assert.Equal(300, near.Count(x => x.BuildingFeature.IsSpecified || x.ConveyorFeature.IsSpecified));
            Assert.All(fronts.Where(other => other != front), other => Assert.True(Flat(front, other) > 600));
        }
        Assert.Equal(all.Length, all.Select(x => x.Entity).Distinct().Count());
        Assert.True(scene.Snapshot.ChunkDecorations is not null);
        Assert.True(scene.Overlay!.Draw.Lines.IsEmpty);

        Assert.Equal(scene.Fingerprint, BattleTheatreMap.CreateScene(null, TestContext.Current.CancellationToken).Fingerprint);

        // The same armies fight on in the live run.
        int before = theatre.CountUnits();
        theatre.StartFighting();
        for (int i = 0; i < 20; i++) Assert.True(theatre.Advance() > TimeSpan.Zero && theatre.LastExtraction > TimeSpan.Zero);
        Assert.Equal(1_000, before);
        Assert.InRange(theatre.CountUnits(), 1, before - 1);
    }

    [Fact]
    public void ASmallerBattleFightsOnOneFrontAtATimeAndKeepsItsStrength()
    {
        using BattleTheatre theatre = BattleTheatreMap.Create(null, unitsPerSide: 200, token: TestContext.Current.CancellationToken);
        Assert.Equal(400, theatre.CountUnits());
        Assert.Equal(0, theatre.FightOnly(0));
        for (int i = 0; i < 200; i++) theatre.Advance();
        int left = theatre.CountUnits();
        // One front has 80 units. The other fronts wait.
        Assert.InRange(left, 320, 399);
        Assert.Equal(400 - left, theatre.FightOnly(1));
        Assert.Equal(400, theatre.CountUnits());
        for (int i = 0; i < 200; i++) theatre.Advance();
        Assert.InRange(theatre.CountUnits(), 320, 399);
    }

    /// <summary>
    /// The full battle on the ground and in the air. <c>FORGELINE_AIR_BATTLE</c> names a file for the times of 2,400 ticks, otherwise the battle is short.
    /// </summary>
    [Fact]
    public void ABattleInTheAirKeepsItsStrengthToo()
    {
        string? report = Environment.GetEnvironmentVariable("FORGELINE_AIR_BATTLE");
        using BattleTheatre theatre = BattleTheatreMap.Create(null, unitsPerSide: 200, airUnitsPerSide: 40, background: report is not null, token: TestContext.Current.CancellationToken);
        Assert.Equal(480, theatre.CountUnits());
        var times = new List<double>();
        int turns = report is null ? 1 : 2, turnTicks = report is null ? 300 : 1_200;
        for (int turn = 0; turn < turns; turn++)
        {
            Assert.Equal(480, theatre.CountUnits() + theatre.FightOnly(turn));
            for (int i = 0; i < turnTicks; i++) times.Add(theatre.Advance().TotalMilliseconds);
            Assert.InRange(theatre.CountUnits(), 360, 479);
        }

        if (report is null) return;
        double[] sorted = [.. times.Skip(20).Order()];
        File.WriteAllText(report, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"ticks {sorted.Length} p50 {At(.5):0.0} p95 {At(.95):0.0} p99 {At(.99):0.0} longest {sorted[^1]:0.0} ms, left {theatre.CountUnits()} of 480, slowest at {string.Join(' ', times.Select((time, tick) => (time, tick)).OrderByDescending(item => item.time).Take(12).Select(item => $"{item.tick}:{item.time:0}"))}"));

        double At(double share) => sorted[(int)(share * (sorted.Length - 1))];
    }

    [Fact]
    public void TheLargestMapHasTwentyFrontsForArmiesOfTheSameSize()
    {
        using BattleTheatre theatre = BattleTheatreMap.Create(null, scale: 2, unitsPerSide: 500, token: TestContext.Current.CancellationToken);
        Assert.Equal(20, theatre.Fronts.Count);
        Assert.Equal(8_192, theatre.Map.Terrain.WorldBounds.Maximum.X);
        Assert.Equal(1_000, theatre.CountUnits());
        theatre.StartFighting();
        for (int i = 0; i < 20; i++) theatre.Advance();
        Assert.InRange(theatre.CountUnits(), 1, 999);
    }

    [Fact]
    public void ALongerRoundGivesTheLargerMapTheSameTimePerFront()
    {
        RtsCameraSettings settings = BattleTheatreTour.CreateCameraSettings(Stops[0], Map, RtsReferenceZoom.CloseTactical, wholeMap: false);
        RtsCameraState start = new RtsCamera(settings).CaptureState();
        Assert.Equal(BattleTheatreTour.PoseAt(Stops, settings, start, 10), BattleTheatreTour.PoseAt(Stops, settings, start, 40, round: 240));
    }

    [Fact]
    public void TheTourVisitsEveryFrontShowsTheWholeMapOnceAndCloses()
    {
        RtsCameraSettings settings = BattleTheatreTour.CreateCameraSettings(Stops[0], Map, RtsReferenceZoom.CloseTactical, wholeMap: false);
        RtsCameraState start = new RtsCamera(settings).CaptureState();
        RtsCameraState[] poses = [.. Enumerable.Range(0, 3_601).Select(i => BattleTheatreTour.PoseAt(Stops, settings, start, i / 60.0))];

        Assert.Equal(poses[0].Target, poses[^1].Target);
        Assert.Equal(poses[0].Distance, poses[^1].Distance, .01f);
        for (int i = 0; i < Stops.Length; i++)
        {
            RtsCameraState pose = poses[i * 3_600 / Stops.Length];
            Assert.True(Vector3.Distance(Stops[i], pose.Target) < .1f);
            Assert.Equal(120, pose.Distance, .1f);
        }
        Assert.Equal(settings.MaximumDistance, poses.Max(pose => pose.Distance), 1f);
        Assert.Equal(2, poses.Skip(1).Take(3_599).Where((pose, i) => pose.Distance > poses[i].Distance && pose.Distance >= poses[i + 2].Distance)
            .Count(pose => pose.Distance < 1_100));
        // No jumps: one picture changes the distance by less than 5 %.
        for (int i = 1; i < poses.Length; i++) Assert.InRange(poses[i].Distance / poses[i - 1].Distance, .95f, 1.05f);
    }

    [Fact]
    public void TheWholeMapFitsOnTheScreen()
    {
        RtsCameraSettings settings = BattleTheatreTour.CreateCameraSettings(Stops[0], Map, RtsReferenceZoom.Strategic, wholeMap: true);
        var camera = new RtsCamera(settings);
        foreach (Vector3 corner in new Vector3[] { new(0, 0, 0), new(4_096, 0, 0), new(0, 0, 4_096), new(4_096, 0, 4_096) })
            Assert.True(camera.WorldToScreen(corner, 1920, 1080).IsVisible, $"{corner}");
    }

    [Fact]
    public void WholeMapAndTourBelongToTheLargeBattleOnly()
    {
        var request = new VisualReferenceCaptureRequest
        {
            OutputRoot = "out", RuntimeRoot = "runtime", Commit = new string('a', 40), Scenes = [VisualReferenceSceneKind.BattleTheatre],
            Zooms = [RtsReferenceZoom.Strategic], Displays = [new(1920, 1080)], Profiles = [RenderQuality.Medium]
        };
        (request with { WholeMap = true }).Validate();
        (request with { CameraPath = ReferenceCameraPath.Fronts }).Validate();
        Assert.Throws<ArgumentException>((request with { WholeMap = true, Zooms = [RtsReferenceZoom.CloseTactical] }).Validate);
        Assert.Throws<ArgumentException>((request with { InspectionDistanceMeters = 40 }).Validate);
        VisualReferenceSceneKind[] village = [VisualReferenceSceneKind.BattleVillage];
        Assert.Throws<ArgumentException>((request with { Scenes = village, WholeMap = true }).Validate);
        Assert.Throws<ArgumentException>((request with { Scenes = village, CameraPath = ReferenceCameraPath.Fronts }).Validate);
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
