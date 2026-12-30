using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // Behind the shadow frame and the small lights. Together they fill the first slot of the constants.
    private const int CloudOffset = LocalLightOffset + GraphicsLocalLightFrame.HeaderBytes;
    private System.Numerics.Vector4 _clouds;

    private void ClearClouds()
    {
        _clouds = default;
        _shadowConstants![_frameIndex].SetData<float>(stackalloc float[4], CloudOffset);
    }

    internal void SetClouds(in GraphicsCloudFrame clouds)
    {
        ValidateRecording();
        clouds.Validate();
        if (!_shadowRecorded || _shadowRecording || _worldDrawRecorded || _airLit || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Clouds follow the shadow pass and precede lit air and all world draws.");
        // The evidence of a frame describes the shadow frame only, so it keeps an open sky.
        if (RecordsFrameEvidence) return;
        _clouds = clouds.ShaderValues;
        ReadOnlySpan<float> values = MemoryMarshal.Cast<System.Numerics.Vector4, float>(MemoryMarshal.CreateReadOnlySpan(ref _clouds, 1));
        _shadowConstants![_frameIndex].SetData(values, CloudOffset);
        RecordCaptureInput(MemoryMarshal.AsBytes(values));
    }
}
