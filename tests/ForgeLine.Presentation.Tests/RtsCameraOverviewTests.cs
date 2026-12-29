using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Presentation.RenderContracts;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RtsCameraOverviewTests
{
    private const float Degree = MathF.PI / 180;

    [Theory]
    [InlineData(2048)]
    [InlineData(3072)]
    [InlineData(4096)]
    public void TheCompleteMapIsVisibleAtEveryYawAndScreenShape(int side)
    {
        AxisAlignedBounds map = Map(side);
        foreach (var (width, height) in new[] { (1920, 1080), (3440, 1440) })
            for (int yaw = 0; yaw < 360; yaw += 15)
            {
                // Starting at a border position must not leave part of the map off screen.
                RtsCamera camera = Create(map, new(40, 0, side - 60), yaw * Degree);
                camera.Update(new RtsCameraInputFrame { ZoomSteps = -200 }, 0, width, height);
                foreach (float x in new[] { map.Minimum.X, map.Maximum.X })
                    foreach (float z in new[] { map.Minimum.Z, map.Maximum.Z })
                        foreach (float y in new[] { map.Minimum.Y, map.Maximum.Y })
                            Assert.True(camera.WorldToScreen(new(x, y, z), width, height).IsVisible, $"{side} m, {yaw} degrees, {width}x{height}: {x} {y} {z}");
                Assert.Equal(-80, camera.PitchRadians / Degree, 2);
            }
    }

    [Fact]
    public void TacticalViewsAreIdenticalWithAndWithoutTheOverview()
    {
        foreach (var zoom in Enum.GetValues<RtsReferenceZoom>())
        {
            var settings = RtsVisualReference.CreateCameraSettings(new(1500, 0, 1500), zoom);
            AssertSameFraming(new RtsCamera(settings).GetMatrices(2560, 1440),
                new RtsCamera(settings.WithOverviewOf(Map(4096))).GetMatrices(2560, 1440));
        }

        // Every zoom between the close and the strategic reference as well.
        var reference = new RtsCamera(RtsVisualReference.CreateCameraSettings(default, RtsReferenceZoom.Strategic));
        var gameplay = new RtsCamera(RtsVisualReference.CreateCameraSettings(default, RtsReferenceZoom.Strategic).WithOverviewOf(Map(4096)));
        for (int i = 0; i < 16; i++)
        {
            reference.Update(new RtsCameraInputFrame { ZoomSteps = 1 }, 0, 1600, 900);
            gameplay.Update(new RtsCameraInputFrame { ZoomSteps = 1 }, 0, 1600, 900);
            AssertSameFraming(reference.GetMatrices(1600, 900), gameplay.GetMatrices(1600, 900));
        }

        // Only the depth range may differ: it never moves anything on the screen.
        static void AssertSameFraming(CameraMatrices expected, CameraMatrices actual)
        {
            Assert.Equal(expected.View, actual.View);
            Assert.Equal(expected.Projection with { M33 = 0, M43 = 0 }, actual.Projection with { M33 = 0, M43 = 0 });
        }
    }

    [Fact]
    public void ThePitchFollowsTheZoomWithoutJumpsAndStepsAreReversible()
    {
        RtsCamera camera = Create(Map(4096), new(2048, 0, 2048), 0);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = 200 }, 0, 1600, 900);
        Assert.Equal(20, camera.Distance, 3);
        Assert.Equal(-40, camera.PitchRadians / Degree, 2);
        var distances = new List<float> { camera.Distance };
        while (camera.Distance < camera.Settings.MaximumDistance)
        {
            float pitch = camera.PitchRadians;
            camera.Update(new RtsCameraInputFrame { ZoomSteps = -1 }, 0, 1600, 900);
            Assert.InRange((pitch - camera.PitchRadians) / Degree, -.001f, 5.5f);
            distances.Add(camera.Distance);
        }

        Assert.InRange(distances.Count, 30, 45);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = 1 }, 0, 1600, 900);
        float inside = camera.Distance;
        camera.Update(new RtsCameraInputFrame { ZoomSteps = 15 }, 0, 1600, 900);
        Assert.True(camera.Distance < 1000);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = -15 }, 0, 1600, 900);
        Assert.Equal(1, camera.Distance / inside, 4);
    }

    [Fact]
    public void AManualPitchStaysAsAnOffsetUntilReset()
    {
        RtsCamera camera = Create(Map(4096), new(2048, 0, 2048), 0);
        camera.Update(new RtsCameraInputFrame { Pitch = 1 }, .2f, 1600, 900);
        float offset = camera.PitchRadians + 55 * Degree;
        Assert.InRange(offset / Degree, 5, 20);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = -200 }, 0, 1600, 900);
        Assert.Equal(-80 * Degree + offset, camera.PitchRadians, 4);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = 13 }, 0, 1600, 900);
        camera.ResetPitch();
        Assert.Equal(-55 * Degree, camera.PitchRadians, 4);

        // An applied state is shown exactly and keeps its own offset.
        var state = camera.CaptureState() with { Distance = 5000, PitchRadians = -30 * Degree };
        camera.ApplyState(state);
        Assert.Equal(state, camera.CaptureState());
    }

    [Theory]
    [InlineData(0.0f)]
    [InlineData(0.08f)]
    public void ZoomToPointerReturnsToThePointedGroundAcrossThePitchCurve(float smoothing)
    {
        var settings = RtsVisualReference.CreateCameraSettings(new(2048, 0, 2048)) with { ZoomToPointerEnabled = true, SmoothingTimeSeconds = smoothing };
        var camera = new RtsCamera(settings.WithOverviewOf(Map(4096)));
        var pointer = new Vector2(400, 700);

        // Picking is most precise up close.
        camera.ApplyState(camera.CaptureState() with { Distance = 60, PitchRadians = -50 * Degree });
        Assert.True(camera.TryScreenPointToWorldOnHorizontalPlane(pointer, 0, 1600, 900, out Vector3 before));
        foreach (float steps in new[] { -20.0f, -8.0f, 25.0f, -30.0f, 36.0f })
        {
            camera.Update(new RtsCameraInputFrame { ZoomSteps = steps, HasPointerPosition = true, PointerPosition = pointer }, .016f, 1600, 900);
            for (int i = 0; i < 200; i++) camera.Update(default, .016f, 1600, 900);
            Assert.InRange(Vector2.Distance(pointer, camera.WorldToScreen(before, 1600, 900).Position), 0, 2);
        }
    }

    [Fact]
    public void DepthSeparatesRoadsFromTheGroundAtEveryDistance()
    {
        RtsCamera camera = Create(Map(4096), new(2048, 0, 2048), 0);
        camera.Update(new RtsCameraInputFrame { ZoomSteps = 200 }, 0, 1600, 900);
        while (true)
        {
            Matrix4x4 projection = camera.GetMatrices(1600, 900).Projection;
            float Depth(float distance) => (projection.M33 * -distance + projection.M43) / distance;
            // Roads lie 3 cm above the ground.
            const float gap = .015f;
            Assert.True(Depth(camera.Distance + gap) < Depth(camera.Distance), $"{camera.Distance} m");
            Assert.True(camera.NearPlane < camera.Distance * .1f);
            if (camera.Distance >= camera.Settings.MaximumDistance) break;
            camera.Update(new RtsCameraInputFrame { ZoomSteps = -1 }, 0, 1600, 900);
        }
    }

    [Fact]
    public void PanningCrossesTheScreenInTheSameTimeThroughoutTheOverview()
    {
        float Seconds(float distance)
        {
            RtsCamera camera = Create(null, default, 0);
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            camera.Update(new RtsCameraInputFrame { Pan = Vector2.UnitX }, .1f, 1600, 900);
            return distance * .1f / camera.Target.Length();
        }

        Assert.Equal(Seconds(1000), Seconds(2500), 3);
        Assert.Equal(Seconds(1000), Seconds(7000), 3);
    }

    [Fact]
    public void SceneryShadowsAndHazeFadeOnlyAboveTheTacticalRange()
    {
        Assert.Equal(1, RtsOverviewDetail.SceneryShare(1200));
        Assert.Equal(0, RtsOverviewDetail.SceneryShare(3000));
        Assert.Equal(1, RtsOverviewDetail.ShadowStrength(1200));
        Assert.Equal(0, RtsOverviewDetail.ShadowStrength(2400));
        float last = 1;
        for (float distance = 1200; distance <= 3000; distance += 50)
        {
            float share = RtsOverviewDetail.SceneryShare(distance);
            Assert.True(share <= last && share <= 1200 * 1200 / (distance * distance) + .0001f);
            last = share;
        }

        Assert.Equal(1, RtsOverviewDetail.SceneryScale(1, .999));
        Assert.Equal(0, RtsOverviewDetail.SceneryScale(0, 0));
        Assert.Equal(0, RtsOverviewDetail.SceneryScale(.5f, .7));

        // The haze over the map stays as strong as at the end of the tactical range.
        var haze = GraphicsAtmosphereSettings.Default;
        Assert.Equal(haze.EffectiveDensity(1200) * 1200, haze.EffectiveDensity(7000) * 7000, 4);
    }

    [Fact]
    public void AFullMapOfSceneryStaysWithinTheInstanceBudgetAndDisappearsInTheOverview()
    {
        var snapshot = new ChunkDecorationSnapshot(ChunkDecorationFixture.Generate(10000, 5));
        var map = new AxisAlignedBounds(Vector3.Zero, new(2048, 20, 2048));
        var settings = new ChunkDecorationRenderSettings { MaximumResidentChunks = 256, MaximumAdmissionsPerPrepare = 256, MaximumResidentInstances = 6000 };
        var cache = new ChunkDecorationResidency();
        RtsCamera At(float distance)
        {
            RtsCamera camera = Create(map, new(640, 0, 640), 0);
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            return camera;
        }
        // Residents may be a reserve; the renderer gives the ones beyond the zoom no size.
        ulong[] Drawn(RtsCamera camera) => cache.World.CurrentSnapshot!.Instances.ToArray()
            .Where(i => VegetationRenderSettings.OverviewScale(i, snapshot.DetailShare(camera)) > 0)
            .Select(i => i.Decoration.StableId).ToArray();

        cache.Prepare(snapshot, default, At(1200), new(1600, 900, 1), settings);
        Assert.InRange(cache.Diagnostics.ResidentInstances, 3000, 6000);
        var kept = Drawn(At(1200)).ToHashSet();
        cache.Prepare(snapshot, default, At(2000), new(1600, 900, 1), settings);
        Assert.InRange(cache.Diagnostics.ResidentInstances, 1, 6000);
        ulong[] fewer = Drawn(At(2000));
        Assert.InRange(fewer.Length, 1, kept.Count - 1);
        Assert.All(fewer, id => Assert.Contains(id, kept));
        cache.Prepare(snapshot, default, At(3000), new(1600, 900, 1), settings);
        Assert.Equal(0, cache.World.InstanceCount);
        cache.Prepare(snapshot, default, At(1200), new(1600, 900, 1), settings with { MaximumResidentInstances = 65536 });
        Assert.Equal(cache.Diagnostics.CandidateInstances, cache.Diagnostics.ResidentInstances);

        // The thinnest level can still be too much. Then the chunks around the camera stay.
        cache.Prepare(snapshot, default, At(2000), new(1600, 900, 1), settings with { MaximumResidentInstances = 200 });
        Assert.InRange(cache.Diagnostics.ResidentInstances, 1, 200);
        Assert.InRange(cache.Diagnostics.RequiredChunks, 1, snapshot.ChunkCount - 1);

        // A reference view keeps the strict budget.
        Assert.Throws<InvalidOperationException>(() => cache.Prepare(snapshot, default,
            ChunkDecorationFixture.Camera(new(640, 0, 640), 3000), new(1600, 900, 1), settings));
    }

    [Fact]
    public void GameplayKeepsTheLargestGeneratedMapResident()
    {
        Assert.False(TerrainResidencySettings.Default.ForGameplay(256).Enabled);
        Assert.Equal(TerrainResidencySettings.Default, TerrainResidencySettings.Default.ForGameplay(257));
    }

    [Fact]
    public void EveryAuthoredMapCanBeZoomedOutCompletely()
    {
        TerrainWorld[] maps = [CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()),
            BattlefieldTerrainFactory.Create(SplitBasinBattlefield.Create(), SplitBasinBattlefield.CreateTerrainRecipe())];
        foreach (TerrainWorld terrain in maps)
        {
            Assert.True(ZoomOut(terrain, smoothing: 0));
            Assert.True(ZoomOut(terrain, smoothing: RtsVisualReference.GameplaySmoothingTimeSeconds));
        }
    }

    [Fact]
    public void ZoomingOutCompletelyWorksForAnyHeightRangeAndMapSize()
    {
        var random = new Random(17);
        float Next(float low, float high) => low + random.NextSingle() * (high - low);
        for (int i = 0; i < 2000; i++)
        {
            Vector3 corner = i % 2 == 0 ? new(0, Next(-60, 0), 0) : new(Next(-900, 900), Next(-60, 0), Next(-900, 900));
            var map = new AxisAlignedBounds(corner, new(corner.X + Next(1200, 9000), Next(1, 160), corner.Z + Next(1200, 9000)));
            Assert.True(ZoomOut(new Plain(map), smoothing: 0), $"{map.Minimum} {map.Maximum}");
        }
    }

    private static bool ZoomOut(ITerrainQuery terrain, float smoothing)
    {
        AxisAlignedBounds map = terrain.WorldBounds;
        var camera = new RtsCamera((RtsVisualReference.CreateCameraSettings(Vector3.Lerp(map.Minimum, map.Maximum, .2f)) with
            { ZoomToPointerEnabled = true, SmoothingTimeSeconds = smoothing }).WithOverviewOf(map));
        camera.AttachTerrain(terrain);
        for (int i = 0; i < 60; i++)
            camera.Update(new RtsCameraInputFrame { ZoomSteps = -1, HasPointerPosition = true, PointerPosition = new(300, 700) }, 1 / 60f, 1600, 900);
        for (int i = 0; i < 120; i++) camera.Update(new RtsCameraInputFrame(), 1 / 60f, 1600, 900);
        Vector2 offset = new Vector2(camera.Target.X, camera.Target.Z) - new Vector2(map.Center.X, map.Center.Z);
        return MathF.Abs(camera.Distance - camera.Settings.MaximumDistance) < 1 && offset.Length() < 1;
    }

    private static AxisAlignedBounds Map(float side) => new(new(0, -20, 0), new(side, 90, side));

    private static RtsCamera Create(AxisAlignedBounds? map, Vector3 target, float yaw)
    {
        var camera = new RtsCamera((RtsVisualReference.CreateCameraSettings(target) with { InitialYawRadians = yaw })
            .WithOverviewOf(map ?? Map(4096)));
        if (map is { } bounds) camera.AttachTerrain(new Plain(bounds));
        return camera;
    }

    private sealed class Plain(AxisAlignedBounds bounds) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => bounds;
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
