using System.Numerics;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

// A second shadow map with everything that does not move. A frame starts with a copy of it and adds what moves.
internal sealed partial class D3D12GraphicsDevice
{
    private ID3D12Resource? _keptShadowMap;
    private FrameTargetUse _keptShadowUse;
    private bool _keptShadowSelected;
    private bool _keptShadowsUsed;

    public int KeptShadowGeneration { get; private set; }
    /// <summary>For tests: a captured frame may show kept shadows too, so that both ways can be compared.</summary>
    internal bool KeepsShadowsInCaptures { get; set; }
    internal bool CanKeepShadows => _directionalShadows.CascadeCount > 1 && (MayUseEarlierFrames || KeepsShadowsInCaptures);

    private CpuDescriptorHandle KeptShadowDsv => new(_shadowDsvHeap!.GetCPUDescriptorHandleForHeapStart(), 1,
        _device.GetDescriptorHandleIncrementSize(DescriptorHeapType.DepthStencilView));

    internal void RenewKeptShadow(int cascade)
    {
        RequireKeptShadows(cascade);
        if (_keptShadowMap is null)
        {
            _keptShadowMap = _barriers!.CreateLastingTarget(_device, _shadowTarget!.Description, FrameTargetUse.DepthWrite, new ClearValue(Format.D32_Float, 1, 0));
            _keptShadowMap.Name = "ForgeLine Kept Shadows";
            _keptShadowUse = FrameTargetUse.DepthWrite;
            _device.CreateDepthStencilView(_keptShadowMap, new DepthStencilViewDescription
            { Format = Format.D32_Float, ViewDimension = DepthStencilViewDimension.Texture2D }, KeptShadowDsv);
            // Retirement publishes the replacement's epoch before a planner may reuse old views.
            // Only the first allocation has no earlier epoch to inherit.
            if (KeptShadowGeneration == 0) KeptShadowGeneration = 1;
        }
        MoveKeptShadows(FrameTargetUse.DepthWrite);
        if (!_keptShadowSelected) _commandList.OMSetRenderTargets(Array.Empty<CpuDescriptorHandle>(), KeptShadowDsv);
        _keptShadowSelected = true;
        ClearShadowView(KeptShadowDsv, cascade);
        SetShadowViewport(cascade);
    }

    internal void UseKeptShadows(uint cascades)
    {
        RequireKeptShadows(0);
        if (cascades >> _shadowCascadeCount != 0) throw new ArgumentOutOfRangeException(nameof(cascades));
        if (cascades != 0)
        {
            if (_keptShadowMap is null) throw new InvalidOperationException("No shadow has been kept.");
            MoveKeptShadows(FrameTargetUse.CopySource);
            // A depth target can only be copied as a whole.
            _barriers!.Transition(_commandList, _shadowTarget!, FrameTargetUse.DepthWrite, FrameTargetUse.CopyTarget);
            _commandList.CopyResource(_shadowTarget!, _keptShadowMap);
            _barriers.Transition(_commandList, _shadowTarget!, FrameTargetUse.CopyTarget, FrameTargetUse.DepthWrite);
        }
        _commandList.OMSetRenderTargets(Array.Empty<CpuDescriptorHandle>(), ShadowDsv);
        for (int cascade = 0; cascades != 0 && cascade < _shadowCascadeCount; cascade++)
            if ((cascades >> cascade & 1) == 0) ClearShadowView(ShadowDsv, cascade);
        _keptShadowSelected = false;
        _keptShadowsUsed = true;
        SetShadowViewport(0);
    }

    private void RequireKeptShadows(int cascade)
    {
        ValidateRecording();
        if (!CanKeepShadows) throw new NotSupportedException("This frame has to draw all of its shadows.");
        if (!_shadowRecording || _keptShadowsUsed) throw new InvalidOperationException("Kept shadows come first in the shadow pass.");
        if ((uint)cascade >= (uint)_shadowCascadeCount) throw new ArgumentOutOfRangeException(nameof(cascade));
    }

    private void ClearShadowView(CpuDescriptorHandle view, int cascade)
    {
        int size = _directionalShadows.Resolution;
        _commandList.ClearDepthStencilView(view, ClearFlags.Depth, 1, 0, [Vortice.Mathematics.RectI.FromLTRB(cascade * size, 0, (cascade + 1) * size, size)]);
    }

    private void MoveKeptShadows(FrameTargetUse use)
    {
        _barriers!.Transition(_commandList, _keptShadowMap!, _keptShadowUse, use);
        _keptShadowUse = use;
    }

    private void ReleaseKeptShadows()
    {
        if (_keptShadowMap is null) return;
        KeptShadowGeneration = checked(KeptShadowGeneration + 1);
        _keptShadowMap.Dispose();
        _keptShadowMap = null;
    }
}
