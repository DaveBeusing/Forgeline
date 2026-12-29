using System.Numerics;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private bool _smokeRecording, _smokeRecorded;
    private D3D12GraphicsPipeline? _smokeLayer;
    private ID3D12Resource? _smokeTarget;
    private int _smokeDescriptor = -1;

    /// <summary>Tests compare it with full resolution. Ordinary captures keep to what the evidence describes.</summary>
    internal bool HalvesSmokeInCaptures { get; set; }

    private static Vortice.Mathematics.Color4 ClearAir => new(0, 0, 0, 1);

    internal bool BeginSmoke()
    {
        ValidateRecording();
        if (!_particleRecording || _smokeRecording || _smokeRecorded) throw new InvalidOperationException("Smoke needs an open particle submission and comes once per frame.");
        // Frames that record evidence keep to the passes that the evidence describes.
        if (_smokeTarget is null || !(MayUseEarlierFrames || HalvesSmokeInCaptures)) return false;
        EnterFramePass(GameFramePass.Smoke);
        _ = DeclaredTarget(GameFrameTarget.Smoke);
        _commandList.ClearRenderTargetView(SmokeRtv, ClearAir);
        _commandList.OMSetRenderTargets(SmokeRtv);
        // Two pixels of the scene are exactly one pixel here, also if their number is odd.
        _commandList.RSSetViewport(0, 0, WorldWidth * .5f, WorldHeight * .5f);
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, HalfOf(WorldWidth), HalfOf(WorldHeight)));
        _smokeRecording = _smokeRecorded = true;
        return true;
    }

    internal void EndSmoke(Vector2 depthRange)
    {
        ValidateRecording();
        if (!_smokeRecording) throw new InvalidOperationException("No smoke is being drawn.");
        _smokeRecording = false;
        EnterFramePass(GameFramePass.SmokeBlend);
        ReadOnlySpan<float> constants = [WorldWidth, WorldHeight, depthRange.X, depthRange.Y];
        DrawFullscreen(_smokeLayer!, SceneRtv, WorldWidth, WorldHeight, constants, _smokeDescriptor, _atmosphereDepthDescriptor);
        SetWorldViewport();
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, WorldWidth, WorldHeight));
    }

    // The view follows the one of the reflections.
    private CpuDescriptorHandle SmokeRtv => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + 7, _rtvDescriptorSize);

    private void CreateSmokeView()
    {
        _smokeLayer?.Dispose(); _smokeLayer = null;
        if (_smokeTarget is null) return;
        _device.CreateRenderTargetView(_smokeTarget, null, SmokeRtv);
        _smokeDescriptor = CreateTargetView(_smokeTarget, Format.R16G16B16A16_Float);
        _smokeLayer = (D3D12GraphicsPipeline)SmokeLayerShader.Create(this);
    }
}
