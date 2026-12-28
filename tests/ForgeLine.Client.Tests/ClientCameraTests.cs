using System.Numerics;
using ForgeLine.Presentation;
using ForgeLine.Presentation.EffectSubmission;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ClientCameraTests
{
    [Fact]
    public void LiveReducedMotionClearsTheRenderJoltWithoutChangingInputPickingOrSavedState()
    {
        var settings = new RtsCameraSettings { InitialTarget = new(128, 0, 128), InitialDistance = 120 };
        var input = new RtsCamera(settings);
        var render = new RtsCamera(settings);
        RtsCameraState saved = input.CaptureState();
        CameraMatrices matrices = input.GetMatrices(1280, 720);
        CameraRay ray = input.ScreenPointToWorldRay(new(640, 360), 1280, 720);
        RenderWorld world = Explosion(input.Target);
        var frame = default(ClientRenderFrame) with { Camera = saved, MetricsActive = true };
        Vector3 expected = CameraShake.Offset(world, render, .25f);
        Assert.NotEqual(Vector3.Zero, expected);

        ClientRenderHost.ApplyCameraShake(render, world, frame, .25f, reference: false);
        Assert.Equal(expected, render.Shake);
        Assert.NotEqual(matrices, render.GetMatrices(1280, 720));
        Assert.Equal(saved, render.CaptureState());
        AssertInputUnchanged();

        frame = frame with { FeedbackSettings = new(ReducedMotion: true) };
        ClientRenderHost.ApplyCameraShake(render, world, frame, .25f, reference: false);
        Assert.Equal(Vector3.Zero, render.Shake);
        Assert.Equal(matrices, render.GetMatrices(1280, 720));
        Assert.Equal(saved, render.CaptureState());
        AssertInputUnchanged();

        frame = frame with { FeedbackSettings = new(ReducedMotion: false) };
        ClientRenderHost.ApplyCameraShake(render, world, frame, .25f, reference: false);
        Assert.Equal(expected, render.Shake);
        AssertInputUnchanged();

        void AssertInputUnchanged()
        {
            Assert.Equal(Vector3.Zero, input.Shake);
            Assert.Equal(saved, input.CaptureState());
            Assert.Equal(matrices, input.GetMatrices(1280, 720));
            Assert.Equal(ray, input.ScreenPointToWorldRay(new(640, 360), 1280, 720));
        }
    }

    [Theory]
    [InlineData("reference")]
    [InlineData("inactive")]
    [InlineData("frontend")]
    [InlineData("paused")]
    [InlineData("help")]
    public void ExistingHostSuspensionGuardsClearThePreviousJolt(string guard)
    {
        var camera = new RtsCamera();
        var frame = default(ClientRenderFrame) with { Camera = camera.CaptureState(), MetricsActive = true };
        frame = guard switch
        {
            "inactive" => frame with { MetricsActive = false },
            "frontend" => frame with { Frontend = default(FrontendSurfaceView) },
            "paused" => frame with { PreAlphaUx = default(PreAlphaUxView) with { Mode = PreAlphaUxMode.Paused } },
            "help" => frame with { PreAlphaUx = default(PreAlphaUxView) with { Mode = PreAlphaUxMode.Help } },
            _ => frame
        };
        camera.Shake = Vector3.One;
        ClientRenderHost.ApplyCameraShake(camera, Explosion(camera.Target), frame, .25f, reference: guard == "reference");
        Assert.Equal(Vector3.Zero, camera.Shake);
    }

    private static RenderWorld Explosion(Vector3 position)
    {
        var effect = new RenderInstance(new(1, 1), new(position, Quaternion.Identity, Vector3.One), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, VfxFeature: new(VfxEffectKind.ExplosionBuilding, 17, 1, false, 100));
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new(101), TimeSpan.FromMilliseconds(50), 1, new[] { effect }));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        return world;
    }
}
