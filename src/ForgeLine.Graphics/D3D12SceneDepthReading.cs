using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

// Compute steps read the depth of the unfinished world, so that it can hide what has not been drawn yet.
internal sealed partial class D3D12GraphicsDevice
{
    private bool _sceneDepthReading;

    internal bool CanReadSceneDepth => DepthDescriptor >= 0;
    internal (int Width, int Height) SceneDepthSize => (WorldWidth, WorldHeight);
    internal (int Width, int Height) LargestSceneDepthSize => (GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Width, _sceneOutput.ResolutionScale),
        GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Height, _sceneOutput.ResolutionScale));
    internal int SceneDepthDescriptor => DepthDescriptor;
    internal ID3D12Resource SceneDepthForReading => _sceneDepthReading ? _depthTarget!
        : throw new InvalidOperationException("Begin to read the scene depth first.");

    internal void BeginSceneDepthReading()
    {
        if (!CanReadSceneDepth) throw new NotSupportedException("The scene depth cannot be read in this frame.");
        if (_sceneDepthReading || _shadowRecording || _motionRecording || _particleRecording || _particleRecorded || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("The scene depth can only be read while the opaque world is drawn.");
        _barriers!.Transition(_commandList, _depthTarget!, FrameTargetUse.DepthWrite, FrameTargetUse.ShaderRead);
        _sceneDepthReading = true;
    }

    internal void EndSceneDepthReading()
    {
        if (!_sceneDepthReading) throw new InvalidOperationException("The scene depth is not being read.");
        _barriers!.Transition(_commandList, _depthTarget!, FrameTargetUse.ShaderRead, FrameTargetUse.DepthWrite);
        _sceneDepthReading = false;
    }

    internal void RequireWritableSceneDepth()
    {
        if (_sceneDepthReading) throw new InvalidOperationException("Nothing can be drawn while the scene depth is read.");
    }
}
