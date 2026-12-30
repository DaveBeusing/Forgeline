using Microsoft.Win32.SafeHandles;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // A hidden window or a stuck display must not stop the render thread for good.
    private static readonly TimeSpan PresentationWaitLimit = TimeSpan.FromMilliseconds(250);
    private GraphicsPresentationSettings _presentation;
    private SwapChainFlags _swapChainFlags;
    private PresentationSignal? _presentationSignal;
    // The display signals once for every presented picture. These signals were not waited for yet.
    private int _unusedPresentationSignals;
    private bool _presentationReady;
    private double _presentationWaitMilliseconds;
    private double _submittedPresentationWaitMilliseconds;

    public GraphicsPresentationSettings Presentation { get { ThrowIfDisposed(); return _presentation; } }

    public double PresentationWaitMilliseconds => _submittedPresentationWaitMilliseconds;

    private bool TearingAllowed => (_swapChainFlags & SwapChainFlags.AllowTearing) != 0;
    private string PresentMode => _presentation.VerticalSync ? "VSync" : TearingAllowed ? "Tearing" : "Immediate";

    public void ConfigurePresentation(GraphicsPresentationSettings settings)
    {
        ThrowIfDisposed();
        ThrowIfRecording();
        if (settings == _presentation) return;
        settings.Hdr.Validate();
        if (settings.Hdr.Enabled != _presentation.Hdr.Enabled) _displayAsked = 0;
        _presentation = settings;
        if (_presentationSignal is not null) _swapChain.MaximumFrameLatency = (uint)settings.MaximumLatency;
        Console.WriteLine($"[graphics:presentation] present={PresentMode} latency={settings.MaximumLatency} hdr={settings.Hdr.Enabled}");
    }

    public void WaitForPresentation()
    {
        ThrowIfDisposed();
        ThrowIfRecording();
        if (_presentationReady || _presentationSignal is null || _surfaceLifecycle.IsSuspended || _surfaceLifecycle.IsOccluded) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (_unusedPresentationSignals > 0 && _presentationSignal.WaitOne(TimeSpan.Zero)) _unusedPresentationSignals--;
        if (!_presentationSignal.WaitOne(PresentationWaitLimit)) _unusedPresentationSignals++;
        _presentationReady = true;
        _presentationWaitMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private SwapChainFlags SupportedSwapChainFlags()
    {
        using IDXGIFactory5? factory = _factory.QueryInterfaceOrNull<IDXGIFactory5>();
        return SwapChainFlags.FrameLatencyWaitableObject |
            (factory?.PresentAllowTearing == true ? SwapChainFlags.AllowTearing : SwapChainFlags.None);
    }

    private void OpenPresentationSignal()
    {
        if ((_swapChainFlags & SwapChainFlags.FrameLatencyWaitableObject) == 0) return;
        _swapChain.MaximumFrameLatency = (uint)_presentation.MaximumLatency;
        nint handle = _swapChain.FrameLatencyWaitableObject;
        if (handle != 0) _presentationSignal = new(handle);
    }

    private SharpGen.Runtime.Result PresentFrame()
    {
        SharpGen.Runtime.Result result = _swapChain.Present(_presentation.VerticalSync ? 1u : 0u,
            !_presentation.VerticalSync && TearingAllowed ? PresentFlags.AllowTearing : PresentFlags.None);
        if (!_presentationReady && _presentationSignal is not null) _unusedPresentationSignals++;
        _presentationReady = false;
        _submittedPresentationWaitMilliseconds = _presentationWaitMilliseconds;
        _presentationWaitMilliseconds = 0;
        return result;
    }

    private sealed class PresentationSignal : WaitHandle
    {
        internal PresentationSignal(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }
}
