using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class GraphicsFramePlanTests
{
    [Theory]
    [InlineData(320, 240, 2)]
    [InlineData(1920, 1080, 3)]
    [InlineData(5120, 2160, 4)]
    public void DirectOutputDescribesExistingResourcesWithoutTransientCopies(int width, int height, int buffers)
    {
        var plan = new GraphicsFramePlan(width, height, buffers);
        Assert.Equal((long)width * height * 4 * buffers, plan.Output.PayloadBytes);
        Assert.Equal((long)width * height * 4, plan.Depth.PayloadBytes);
        Assert.Equal(GraphicsFrameTargetLifetime.BackBuffer, plan.Output.Lifetime);
        Assert.Equal(GraphicsFrameTargetLifetime.Surface, plan.Depth.Lifetime);
        Assert.Equal(0, plan.TransientPayloadBytes);
    }

    [Theory]
    [InlineData(0, 1, 3)]
    [InlineData(1, -1, 3)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 1, 5)]
    public void SuspendedSizesAndUnsupportedBufferCountsHaveNoActivePlan(int width, int height, int buffers) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsFramePlan(width, height, buffers));

    [Fact]
    public void OutputSpaceOverlayCannotReturnToWorld()
    {
        var state = new GraphicsFramePassState();
        Assert.False(state.Enter(GraphicsFramePass.World));
        Assert.True(state.Enter(GraphicsFramePass.Overlay));
        Assert.False(state.Enter(GraphicsFramePass.Overlay));
        Assert.Throws<InvalidOperationException>(() => state.Enter(GraphicsFramePass.World));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.Enter((GraphicsFramePass)42));
    }

    [Fact]
    public void LargeTargetAccountingDoesNotOverflow32BitArithmetic()
    {
        var plan = new GraphicsFramePlan(16384, 16384, 4);
        Assert.Equal(4_294_967_296L, plan.Output.PayloadBytes);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void TargetsOfOneFrameExistOnceForEveryBufferCount(int buffers)
    {
        var plan = new GraphicsFramePlan(1920, 1080, buffers, linearScene: true, shadowResolution: 4096);
        Assert.Equal(16_588_800, plan.Scene!.Value.PayloadBytes);
        Assert.Equal(67_108_864, plan.Shadow!.Value.PayloadBytes);
        Assert.Equal(83_697_664, plan.TransientPayloadBytes);
        Assert.Equal(GraphicsFrameTargetFormat.Rgba16Float, plan.Scene.Value.Format);
        Assert.Equal((GraphicsFrameTargetLifetime.Surface, GraphicsFrameTargetLifetime.Surface), (plan.Scene.Value.Lifetime, plan.Shadow.Value.Lifetime));
    }

    [Theory]
    [InlineData(1920, 1080, 1f, 8_294_400, 33_177_600)]
    [InlineData(1920, 1080, .5f, 2_073_600, 8_294_400)]
    public void MotionAndHistoryScaleWithTheWorldResolution(int width, int height, float scale, long motion, long history)
    {
        var plain = new GraphicsFramePlan(width, height, 3, linearScene: true, resolutionScale: scale);
        var plan = new GraphicsFramePlan(width, height, 3, linearScene: true, resolutionScale: scale, temporal: true);
        Assert.True(plan.DepthShaderReadable);
        Assert.Equal((motion, history), (plan.Motion!.Value.PayloadBytes, plan.History!.Value.PayloadBytes));
        // The older pictures outlive a frame, so they cannot share memory with its other targets.
        Assert.Equal(plain.TransientPayloadBytes + motion, plan.TransientPayloadBytes);
        Assert.Throws<ArgumentException>(() => new GraphicsFramePlan(width, height, 3, temporal: true));
    }

    [Theory]
    [InlineData(1920, 1080, 1f, 4_147_200)]
    [InlineData(1920, 1080, .5f, 1_036_800)]
    [InlineData(641, 481, 1f, 617_765)]
    public void OcclusionScalesWithTheWorldResolution(int width, int height, float scale, long bytes)
    {
        var plan = new GraphicsFramePlan(width, height, 3, linearScene: true, resolutionScale: scale, ambientOcclusion: true);
        Assert.True(plan.DepthShaderReadable);
        Assert.Equal((plan.Depth.Width, plan.Depth.Height), (plan.Occlusion!.Value.Width, plan.Occlusion.Value.Height));
        Assert.Equal((plan.Depth.Width + 1) / 2, plan.OcclusionSearch!.Value.Width);
        Assert.Equal(bytes, plan.Occlusion.Value.PayloadBytes + plan.OcclusionSearch.Value.PayloadBytes);
        Assert.Throws<ArgumentException>(() => new GraphicsFramePlan(width, height, 3, ambientOcclusion: true));
    }

    [Theory]
    [InlineData(0.0f)]
    [InlineData(-1.0f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(17.0f)]
    public void InvalidSceneExposureIsRejected(float exposure) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsSceneOutputSettings(true, exposure, true).Validate());
}
