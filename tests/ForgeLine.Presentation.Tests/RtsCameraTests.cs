using System.Numerics;
using ForgeLine.Input;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RtsCameraTests
{
    [Theory]
    [InlineData(0f, -1f, 0f)]
    [InlineData(0f, 1f, 0f)]
    [InlineData(1.2f, -1f, 0f)]
    [InlineData(1.2f, 1f, 0f)]
    [InlineData(-2.4f, 0f, 1f)]
    [InlineData(-2.4f, 0f, -1f)]
    public void PanAxesAgreeWithProjectedViewAtEveryYaw(float yaw, float x, float y)
    {
        var camera = new RtsCamera(StableMovementSettings() with { InitialYawRadians = yaw });
        Vector3 initial = camera.Target;
        camera.Update(Frame(pan: new(x, y)), 0.1f, 1600, 900);
        Vector2 projectedMovement = camera.WorldToScreen(initial, 1600, 900).Position - new Vector2(800, 450);
        if (x != 0) Assert.True(projectedMovement.X * x < 0);
        if (y != 0) Assert.True(projectedMovement.Y * y > 0);
    }

    [Theory]
    [InlineData(ForgeLine.Platform.PlatformKey.A, 0, 450)]
    [InlineData(ForgeLine.Platform.PlatformKey.Left, 0, 450)]
    [InlineData(ForgeLine.Platform.PlatformKey.D, 1599, 450)]
    [InlineData(ForgeLine.Platform.PlatformKey.Right, 1599, 450)]
    [InlineData(ForgeLine.Platform.PlatformKey.W, 800, 0)]
    [InlineData(ForgeLine.Platform.PlatformKey.S, 800, 899)]
    public void KeyboardAndEdgePanHaveEquivalentDirections(ForgeLine.Platform.PlatformKey key, int x, int y)
    {
        var keyboard = new RtsCamera(StableMovementSettings());
        var edge = new RtsCamera(StableMovementSettings() with { EdgeScrollEnabled = true });
        var input = new InputState();
        input.Apply(ForgeLine.Platform.PlatformInputEvent.KeyChanged(ForgeLine.Platform.PlatformInputEventKind.KeyDown, key));
        keyboard.Update(new RtsCameraActionMapper().Map(input), 0.1f, 1600, 900);
        edge.Update(Frame(hasPointerPosition: true, pointerPosition: new(x, y)), 0.1f, 1600, 900);
        Assert.InRange(Vector3.Dot(Vector3.Normalize(keyboard.Target), Vector3.Normalize(edge.Target)), 0.9999f, 1.0001f);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    public void HorizontalPanDistanceMatchesElapsedTimeAcrossFrameRates(int frames)
    {
        var camera = new RtsCamera(StableMovementSettings());
        for (int i = 0; i < frames; i++) camera.Update(Frame(pan: Vector2.UnitX), 1f / frames, 960, 540);
        Assert.InRange(Vector3.Distance(camera.Target, camera.GroundRight * camera.Settings.BasePanSpeedUnitsPerSecond), 0, 0.001f);
    }

    [Theory]
    [InlineData(-1, 450)]
    [InlineData(1600, 450)]
    [InlineData(800, -1)]
    [InlineData(800, 900)]
    public void PointerOutsideResizedViewportDoesNotEdgePan(int x, int y)
    {
        var camera = new RtsCamera(StableMovementSettings() with { EdgeScrollEnabled = true });
        camera.Update(Frame(hasPointerPosition: true, pointerPosition: new(x, y)), 1, 1600, 900);
        Assert.Equal(Vector3.Zero, camera.Target);
    }

    [Fact]
    public void KeyboardPanIsFrameRateIndependent()
    {
        var settings = StableMovementSettings();
        var singleStep = new RtsCamera(settings);
        var splitSteps = new RtsCamera(settings);
        RtsCameraInputFrame input = Frame(pan: new Vector2(0.0f, 1.0f));

        singleStep.Update(input, 1.0f, 1600, 900);

        for (int index = 0; index < 10; index++)
        {
            splitSteps.Update(input, 0.1f, 1600, 900);
        }

        Assert.InRange(
            Vector3.Distance(singleStep.Target, splitSteps.Target),
            0.0f,
            0.0001f);
    }

    [Fact]
    public void ZoomNeverCrossesConfiguredLimits()
    {
        var settings = StableMovementSettings() with
        {
            InitialDistance = 50.0f,
            MinimumDistance = 20.0f,
            MaximumDistance = 100.0f
        };
        var camera = new RtsCamera(settings);

        camera.Update(Frame(zoomSteps: 100.0f), 0.0f, 1600, 900);
        Assert.Equal(20.0f, camera.Distance);

        camera.Update(Frame(zoomSteps: -100.0f), 0.0f, 1600, 900);
        Assert.Equal(100.0f, camera.Distance);
    }

    [Fact]
    public void PanningRemainsCameraRelativeAfterRotation()
    {
        var settings = StableMovementSettings() with
        {
            BasePanSpeedUnitsPerSecond = 10.0f,
            RotationSpeedRadiansPerSecond = MathF.PI / 2.0f
        };
        var camera = new RtsCamera(settings);

        camera.Update(
            Frame(
                pan: new Vector2(0.0f, 1.0f),
                rotation: 1.0f),
            1.0f,
            1600,
            900);

        Assert.InRange(camera.Target.X, 9.999f, 10.001f);
        Assert.InRange(MathF.Abs(camera.Target.Z), 0.0f, 0.001f);
    }

    [Fact]
    public void ScreenCenterRayAlignsWithCameraForwardDirection()
    {
        var camera = new RtsCamera(StableMovementSettings());

        CameraRay ray = camera.ScreenPointToWorldRay(
            new Vector2(800.0f, 450.0f),
            1600,
            900);

        Vector3 expected = Vector3.Normalize(camera.Target - camera.Position);
        float alignment = Vector3.Dot(expected, ray.Direction);

        Assert.InRange(alignment, 0.9999f, 1.0001f);
    }

    [Fact]
    public void ScreenWorldGroundRoundTripReturnsOriginalTarget()
    {
        var camera = new RtsCamera(StableMovementSettings());
        ScreenProjection projected = camera.WorldToScreen(camera.Target, 1600, 900);

        bool hit = camera.TryScreenPointToWorldOnHorizontalPlane(
            projected.Position,
            camera.Target.Y,
            1600,
            900,
            out Vector3 worldPoint);

        Assert.True(hit);
        Assert.InRange(Vector3.Distance(camera.Target, worldPoint), 0.0f, 0.005f);
    }

    [Fact]
    public void TargetProjectsToViewportCenter()
    {
        var camera = new RtsCamera(StableMovementSettings());

        ScreenProjection projection = camera.WorldToScreen(
            camera.Target,
            1600,
            900);

        Assert.True(projection.IsVisible);
        Assert.InRange(projection.Position.X, 799.99f, 800.01f);
        Assert.InRange(projection.Position.Y, 449.99f, 450.01f);
    }

    [Fact]
    public void ProjectionChangesWhenViewportAspectChanges()
    {
        var camera = new RtsCamera(StableMovementSettings());

        CameraMatrices wide = camera.GetMatrices(1600, 900);
        CameraMatrices square = camera.GetMatrices(900, 900);

        Assert.NotEqual(wide.Projection.M11, square.Projection.M11);
        Assert.Equal(wide.Projection.M22, square.Projection.M22);
    }

    [Fact]
    public void CameraStateTransferPreservesViewWithoutSharingMutableCamera()
    {
        var settings =
            StableMovementSettings();
        var source =
            new RtsCamera(settings);
        var copy =
            new RtsCamera(settings);

        source.Update(
            Frame(
                pan: new Vector2(0.4f, 0.8f),
                rotation: 0.5f,
                pitch: -0.25f,
                zoomSteps: -2.0f,
                hasPointerPosition: true,
                pointerPosition: new Vector2(320.0f, 240.0f)),
            0.5f,
            1600,
            900);

        RtsCameraState state =
            source.CaptureState();
        copy.ApplyState(
            state);

        Assert.Equal(
            source.Target,
            copy.Target);
        Assert.Equal(
            source.YawRadians,
            copy.YawRadians);
        Assert.Equal(
            source.PitchRadians,
            copy.PitchRadians);
        Assert.Equal(
            source.Distance,
            copy.Distance);
        Assert.Equal(
            source.GetMatrices(1600, 900),
            copy.GetMatrices(1600, 900));

        source.Update(
            Frame(
                pan: new Vector2(1.0f, 0.0f)),
            0.25f,
            1600,
            900);

        Assert.NotEqual(
            source.Target,
            copy.Target);
    }

    [Fact]
    public void EdgeScrollMovesCameraWhenPointerEntersConfiguredZone()
    {
        var settings = StableMovementSettings() with
        {
            EdgeScrollEnabled = true,
            EdgeScrollZonePixels = 20.0f
        };
        var camera = new RtsCamera(settings);

        camera.Update(
            Frame(
                hasPointerPosition: true,
                pointerPosition: new Vector2(0.0f, 450.0f)),
            1.0f,
            1600,
            900);

        Assert.True(camera.Target.X > 0.0f);
    }

    [Fact]
    public void DragPanUsesPointerDeltaWithoutFrameTimeScaling()
    {
        var settings = StableMovementSettings() with
        {
            DragPanUnitsPerPixelAtReferenceDistance = 1.0f
        };
        var camera = new RtsCamera(settings);

        camera.Update(
            Frame(
                dragPan: true,
                hasPointerPosition: true,
                pointerPosition: new Vector2(100.0f, 100.0f),
                pointerDelta: new Vector2(5.0f, 0.0f)),
            0.001f,
            1600,
            900);

        Assert.InRange(camera.Target.X, 4.999f, 5.001f);
    }

    [Theory]
    [InlineData(1600, 900, 1300, 200)]
    [InlineData(1600, 900, 40, 860)]
    [InlineData(3440, 1440, 3300, 60)]
    public void ZoomToPointerKeepsThePointedGroundFixedOnEveryFrame(int width, int height, int x, int y)
    {
        foreach (float smoothing in new[] { 0.0f, RtsVisualReference.GameplaySmoothingTimeSeconds })
        {
            var pointer = new Vector2(x, y);
            RtsCameraInputFrame Input(int frame) =>
                Frame(zoomSteps: frame < 40 ? 1 : 0, hasPointerPosition: true, pointerPosition: pointer);

            // Picking is most precise up close, so the reference point comes from the end of the zoom.
            var closest = new RtsCamera(GameplaySettings(smoothing));
            for (int frame = 0; frame < 240; frame++) closest.Update(Input(frame), 1f / 60, width, height);
            Assert.Equal(closest.Settings.MinimumDistance, closest.Distance);
            Assert.True(closest.TryScreenPointToWorldOnHorizontalPlane(pointer, 0, width, height, out Vector3 ground));

            var camera = new RtsCamera(GameplaySettings(smoothing));
            Assert.InRange(Vector2.Distance(pointer, camera.WorldToScreen(ground, width, height).Position), 0, 2);
            for (int frame = 0; frame < 240; frame++)
            {
                camera.Update(Input(frame), 1f / 60, width, height);
                Assert.InRange(Vector2.Distance(pointer, camera.WorldToScreen(ground, width, height).Position), 0, 2);
            }
        }
    }

    [Fact]
    public void ZoomingOutWithTheSamePointerReturnsToTheStart()
    {
        var camera = new RtsCamera(GameplaySettings(0));
        Vector3 start = camera.Target;
        var pointer = new Vector2(1200, 300);
        camera.Update(Frame(zoomSteps: 6, hasPointerPosition: true, pointerPosition: pointer), 0, 1600, 900);
        Assert.True(Vector3.Distance(start, camera.Target) > 10);
        camera.Update(Frame(zoomSteps: -6, hasPointerPosition: true, pointerPosition: pointer), 0, 1600, 900);
        Assert.InRange(Vector3.Distance(start, camera.Target), 0, 0.01f);
    }

    [Fact]
    public void ZoomUsesTheScreenCenterWithoutPointerOrWhenDisabled()
    {
        var noPointer = new RtsCamera(GameplaySettings(0));
        noPointer.Update(Frame(zoomSteps: 5), 0, 1600, 900);
        Assert.Equal(Vector3.Zero, noPointer.Target);

        var disabled = new RtsCamera(GameplaySettings(0) with { ZoomToPointerEnabled = false });
        disabled.Update(Frame(zoomSteps: 5, hasPointerPosition: true, pointerPosition: new(1500, 100)), 0, 1600, 900);
        Assert.Equal(Vector3.Zero, disabled.Target);
    }

    [Fact]
    public void ZoomTowardTheSkyStaysFiniteAndBounded()
    {
        var camera = new RtsCamera(GameplaySettings(0) with
        {
            InitialPitchRadians = -10 * MathF.PI / 180, MaximumPitchRadians = -5 * MathF.PI / 180
        });
        float before = camera.Distance;
        camera.Update(Frame(zoomSteps: 3, hasPointerPosition: true, pointerPosition: new(800, 0)), 0, 1600, 900);
        Assert.InRange(camera.Target.Length(), 1, 4.01f * (before - camera.Distance));
        Assert.Equal(0, camera.Target.Y);
    }

    [Fact]
    public void SmoothMotionIsIndependentOfFrameRate()
    {
        RtsCameraState expected = Run(60);
        foreach (int rate in new[] { 30, 144 })
        {
            RtsCameraState actual = Run(rate);
            Assert.InRange(Vector3.Distance(expected.Target, actual.Target), 0, 0.5f);
            Assert.InRange(MathF.Abs(expected.YawRadians - actual.YawRadians), 0, 0.001f);
            Assert.InRange(MathF.Abs(expected.PitchRadians - actual.PitchRadians), 0, 0.001f);
            Assert.InRange(MathF.Abs(expected.Distance - actual.Distance), 0, 0.01f);
        }

        static RtsCameraState Run(int rate)
        {
            var camera = new RtsCamera(GameplaySettings(RtsVisualReference.GameplaySmoothingTimeSeconds));
            var pointer = new Vector2(1100, 300);
            void Hold(double seconds, RtsCameraInputFrame input)
            {
                for (int i = 0; i < (int)Math.Round(seconds * rate); i++) camera.Update(input, 1f / rate, 1600, 900);
            }

            Hold(1, Frame(pan: new(1, 0)));
            camera.Update(Frame(zoomSteps: 4, hasPointerPosition: true, pointerPosition: pointer), 0, 1600, 900);
            Hold(0.5, Frame(rotation: 1, pitch: 0.2f));
            Hold(0.5, Frame(pan: new(0, 1)));
            Hold(2, Frame());
            return camera.CaptureState();
        }
    }

    [Fact]
    public void SmoothPanFollowsTheSamePathAtEveryFrameRate()
    {
        var slow = new RtsCamera(GameplaySettings(0.08f));
        var fast = new RtsCamera(GameplaySettings(0.08f));
        for (int i = 0; i < 6; i++) slow.Update(Frame(pan: Vector2.UnitX), 1f / 30, 1600, 900);
        for (int i = 0; i < 24; i++) fast.Update(Frame(pan: Vector2.UnitX), 1f / 120, 1600, 900);
        Assert.InRange(Vector3.Distance(slow.Target, fast.Target), 0, 0.01f);
    }

    [Fact]
    public void GlideReachesItsTargetInBoundedTimeAndThenStopsChanging()
    {
        var camera = new RtsCamera(GameplaySettings(RtsVisualReference.GameplaySmoothingTimeSeconds));
        var destination = new Vector3(3000, 12, -2500);
        camera.GlideTo(destination);
        Assert.Equal(Vector3.Zero, camera.Target);
        camera.Update(Frame(), 1f / 60, 1600, 900);
        Assert.InRange(Vector3.Distance(camera.Target, destination), 1, destination.Length() - 1);
        for (int i = 0; i < 60; i++) camera.Update(Frame(), 1f / 60, 1600, 900);
        Assert.Equal(destination, camera.Target);
        RtsCameraState settled = camera.CaptureState();
        camera.Update(Frame(), 1f / 60, 1600, 900);
        Assert.Equal(settled, camera.CaptureState());
    }

    [Theory]
    [InlineData("pan")]
    [InlineData("zoom")]
    [InlineData("rotate")]
    [InlineData("pitch")]
    [InlineData("drag")]
    public void ManualInputEndsAGlideNearTheDisplayedPosition(string kind)
    {
        var camera = new RtsCamera(GameplaySettings(RtsVisualReference.GameplaySmoothingTimeSeconds));
        camera.GlideTo(new(3000, 0, 0));
        for (int i = 0; i < 3; i++) camera.Update(Frame(), 1f / 60, 1600, 900);
        Vector3 interrupted = camera.Target;
        camera.Update(kind switch
        {
            "pan" => Frame(pan: Vector2.UnitY),
            "zoom" => Frame(zoomSteps: 1),
            "rotate" => Frame(rotation: 1),
            "pitch" => Frame(pitch: 1),
            _ => Frame(dragPan: true, pointerDelta: new(2, 0))
        }, 1f / 60, 1600, 900);
        for (int i = 0; i < 90; i++) camera.Update(Frame(), 1f / 60, 1600, 900);
        Assert.InRange(Vector3.Distance(interrupted, camera.Target), 0, 10);
    }

    [Fact]
    public void WithoutSmoothingGlideAndInputApplyAtOnce()
    {
        var camera = new RtsCamera(StableMovementSettings());
        camera.GlideTo(new(50, 1, 60));
        Assert.Equal(new Vector3(50, 1, 60), camera.Target);
        camera.Update(Frame(rotation: 1, zoomSteps: 1), 0.5f, 1600, 900);
        RtsCameraState state = camera.CaptureState();
        camera.Update(Frame(), 0.5f, 1600, 900);
        Assert.Equal(state, camera.CaptureState());
    }

    [Fact]
    public void DraggingMovesASmoothCameraWithoutDelay()
    {
        var instant = new RtsCamera(GameplaySettings(0));
        var smooth = new RtsCamera(GameplaySettings(RtsVisualReference.GameplaySmoothingTimeSeconds));
        var drag = Frame(dragPan: true, hasPointerPosition: true, pointerPosition: new(800, 450), pointerDelta: new(20, -8));
        instant.Update(drag, 1f / 60, 1600, 900);
        smooth.Update(drag, 1f / 60, 1600, 900);
        Assert.InRange(Vector3.Distance(instant.Target, smooth.Target), 0, 0.001f);
    }

    [Fact]
    public void AppliedStateAndDisabledSmoothingDropPendingMotion()
    {
        var camera = new RtsCamera(GameplaySettings(RtsVisualReference.GameplaySmoothingTimeSeconds));
        RtsCameraState start = camera.CaptureState();
        camera.GlideTo(new(500, 0, 0));
        camera.ApplyState(start);
        camera.Update(Frame(), 1, 1600, 900);
        Assert.Equal(start, camera.CaptureState());

        camera.GlideTo(new(500, 0, 0));
        camera.ConfigureControls(false, 1, zoomToPointerEnabled: true, smoothingTimeSeconds: 0);
        Assert.Equal(new Vector3(500, 0, 0), camera.Target);
        Assert.Throws<ArgumentOutOfRangeException>(() => camera.ConfigureControls(false, 1, true, float.NaN));
    }

    private static RtsCameraSettings GameplaySettings(float smoothing) =>
        RtsVisualReference.CreateCameraSettings(Vector3.Zero, RtsReferenceZoom.Strategic) with
        {
            EdgeScrollEnabled = false, ZoomToPointerEnabled = true, SmoothingTimeSeconds = smoothing
        };

    private static RtsCameraSettings StableMovementSettings() =>
        new()
        {
            EdgeScrollEnabled = false,
            InitialDistance = 90.0f,
            PanReferenceDistance = 90.0f,
            MinimumPanSpeedScale = 1.0f,
            MaximumPanSpeedScale = 1.0f
        };

    private static RtsCameraInputFrame Frame(
        Vector2? pan = null,
        float rotation = 0.0f,
        float pitch = 0.0f,
        float zoomSteps = 0.0f,
        bool dragPan = false,
        bool hasPointerPosition = false,
        Vector2? pointerPosition = null,
        Vector2? pointerDelta = null) =>
        new(
            pan ?? Vector2.Zero,
            rotation,
            pitch,
            zoomSteps,
            dragPan,
            hasPointerPosition,
            pointerPosition ?? Vector2.Zero,
            pointerDelta ?? Vector2.Zero);
}
