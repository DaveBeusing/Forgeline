using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private bool _sceneReflections, _reflectionRecorded;
    private D3D12GraphicsPipeline? _reflectionCopy;
    private ID3D12Resource? _reflectionTarget;
    private int _reflectionDescriptor = -1;

    public bool SceneReflections => _sceneReflections && _sceneOutput.Enabled && _particleDepth;

    public void ConfigureSceneReflections(bool enabled)
    {
        ThrowIfDisposed(); ThrowIfRecording();
        if (enabled == _sceneReflections) return;
        if (enabled && !_sceneOutput.Enabled) throw new InvalidOperationException("Reflections require linear scene composition.");
        // What mirrors the scene is drawn together with the particles and finds its reflections with the scene depth.
        if (enabled) ConfigureParticleDepth(true);
        WaitForIdle();
        ReleaseRenderTargets();
        _reflectionCopy?.Dispose(); _reflectionCopy = null;
        _sceneReflections = enabled;
        ResetFrameMeasurements();
        try
        {
            CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
            if (enabled) _reflectionCopy = (D3D12GraphicsPipeline)SceneReflectionShader.CreateCopy(this);
        }
        catch (Exception exception)
        {
            ReleaseRenderTargets();
            _failure = new GraphicsDeviceException("Scene reflection configuration failed.", exception);
            throw;
        }
    }

    // Nobody can read the target it draws into, so what mirrors the scene gets a copy of half its size.
    private void RecordReflectionCopy()
    {
        if (!SceneReflections) return;
        EnterFramePass(GameFramePass.CopyReflection);
        _ = DeclaredTarget(GameFrameTarget.Reflection);
        ReadOnlySpan<float> constants = [1f / WorldWidth, 1f / WorldHeight, 0, 0];
        DrawFullscreen(_reflectionCopy!, ReflectionRtv, HalfOf(WorldWidth), HalfOf(WorldHeight), constants, _sceneDescriptor);
        SetWorldViewport();
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, WorldWidth, WorldHeight));
        _reflectionRecorded = true;
    }

    // The view follows those of temporal antialiasing.
    private CpuDescriptorHandle ReflectionRtv => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + 6, _rtvDescriptorSize);

    private void CreateReflectionView()
    {
        if (_reflectionTarget is null) return;
        _device.CreateRenderTargetView(_reflectionTarget, null, ReflectionRtv);
        _reflectionDescriptor = CreateTargetView(_reflectionTarget, Format.R16G16B16A16_Float);
    }
}
