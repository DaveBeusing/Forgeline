using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // The light block follows the shadow frame in the same constant buffer view, so receivers need no further root binding.
    private const int LocalLightOffset = ShadowFrameWords * sizeof(float);
    private const int LocalLightArenaBytes = (LocalLightOffset + GraphicsLocalLightFrame.ByteCount + 255) / 256 * 256;
    private readonly byte[] _localLightBytes = new byte[GraphicsLocalLightFrame.ByteCount];
    private GraphicsLocalLightSettings _localLights;
    private int _submittedLocalLights;
    private int _localLightCount;

    public bool SupportsLocalLights => SupportsDirectionalShadows;

    public GraphicsLocalLightSettings LocalLights
    {
        get { ThrowIfDisposed(); return _localLights; }
    }

    public void ConfigureLocalLights(GraphicsLocalLightSettings settings)
    {
        ThrowIfDisposed();
        ThrowIfRecording();
        settings.Validate();
        if (settings.Enabled && !_directionalShadows.Enabled)
            throw new NotSupportedException("Local lights use the directional shadow receiver binding and need shadows enabled.");
        if (settings == _localLights) return;
        WaitForIdle();
        _localLights = settings;
        _submittedLocalLights = 0;
    }

    /// <summary>Offset of the first draw constants, behind everything that all receivers share.</summary>
    private int FirstConstantOffset => _localLights.Enabled ? LocalLightArenaBytes : 256;

    // A frame without lights must not read the lights of an older frame.
    private void ClearLocalLights()
    {
        _localLightCount = 0;
        if (_localLights.Enabled) _shadowConstants![_frameIndex].SetData<float>([0, 0, 0, 0], LocalLightOffset);
    }

    internal void SetLocalLights(GraphicsLocalLightFrame frame)
    {
        ValidateRecording();
        if (!_localLights.Enabled || !_shadowRecorded || _shadowRecording || _worldDrawRecorded || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Local lights follow the shadow pass and precede all world draws.");
        if (frame.Count > _localLights.Capacity) throw new ArgumentException("Local lights exceed the selected quality limit.", nameof(frame));
        frame.CopyTo(_localLightBytes);
        _shadowConstants![_frameIndex].SetData<byte>(_localLightBytes, LocalLightOffset);
        RecordCaptureInput(_localLightBytes);
        _localLightCount = frame.Count;
    }

    internal void BindParticleLocalLights(D3D12GraphicsPipeline pipeline)
    {
        if (!_localLights.Enabled || !_shadowRecorded || _shadowRecording || !_particleRecording)
            throw new InvalidOperationException("Particle lighting requires the completed local-light frame.");
        _commandList.SetGraphicsRootConstantBufferView(checked((uint)(2 + pipeline.Description.PixelTextureCount)),
            _shadowConstants![_frameIndex].GPUVirtualAddress);
    }
}
