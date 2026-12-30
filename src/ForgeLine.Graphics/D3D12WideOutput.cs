using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

/// <summary>
/// Pictures for displays with a wide range of brightness. The frame draws the ordinary picture into a target of its own, with
/// the same pipelines as always. A last step turns it into the signal of the display and adds the light above white.
/// </summary>
internal sealed partial class D3D12GraphicsDevice
{
    private const Format WideFormat = Format.R10G10B10A2_UNorm;
    private const ColorSpaceType WideColors = ColorSpaceType.RgbFullG2084NoneP2020, OrdinaryColors = ColorSpaceType.RgbFullG22NoneP709;
    private static readonly TimeSpan s_displayInterval = TimeSpan.FromSeconds(1);
    private nint _windowHandle, _knownMonitor;
    private IDXGIFactory1? _displayFactory;
    private long _displayAsked;
    private GraphicsDisplay _display;
    // The driver refused wide pictures on this monitor. Asking again every second would make the window flicker.
    private nint _refusedMonitor;
    private bool _wide, _wideScene;
    private ID3D12Resource? _windowTarget;
    private int _windowDescriptor = -1;
    private D3D12GraphicsPipeline? _wideWithScene, _wideInterface;
    private GraphicsHdrCalibration? _calibration;

    public GraphicsDisplay Display { get { ThrowIfDisposed(); return _display; } }

    /// <summary>Tests describe a display that is not there. Its pictures only go to <see cref="CaptureWide"/>.</summary>
    internal GraphicsDisplay? AssumedDisplay { get; set; }

    private Format WindowFormat => _wide ? WideFormat : BackBufferFormat;
    private ID3D12Resource WindowPicture => _windowTarget ?? _renderTargets[_frameIndex];
    private float WidePeakNits => _presentation.Hdr.PeakNits > 0 ? _presentation.Hdr.PeakNits : _display.UsablePeak;

    public void ShowHdrCalibration(GraphicsHdrCalibration? place)
    {
        ThrowIfDisposed();
        _calibration = place;
    }

    /// <summary>Notices another monitor and the switch in Windows, also while the game runs.</summary>
    private void FollowDisplay()
    {
        if (_surfaceLifecycle.IsSuspended) return;
        long now = Stopwatch.GetTimestamp();
        if (_displayAsked != 0 && Stopwatch.GetElapsedTime(_displayAsked, now) < s_displayInterval) return;
        _displayAsked = now;
        GraphicsDisplay display = AssumedDisplay ?? AskDisplay();
        bool wide = _presentation.Hdr.Enabled && display.Hdr == GraphicsHdrState.Available;
        if (wide != _wide && !ChangeWindowFormat(wide)) display = display with { Hdr = GraphicsHdrState.NotSupported };
        display = display with { Active = _wide };
        if (display == _display) return;
        _display = display;
        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"[graphics:display] hdr={display.Hdr} active={display.Active} peakNits={display.PeakNits:F0} lowestNits={display.LowestNits:F4}"));
    }

    private GraphicsDisplay AskDisplay()
    {
        if (!_configuration.KeepsInterfaceShare) return new(GraphicsHdrState.NotSupported, false, 0, 0);
        nint monitor = MonitorFromWindow(_windowHandle, 2);
        bool current = _displayFactory?.IsCurrent == true;
        if (current && monitor == _knownMonitor) return _display with { Active = false };
        if (!current)
        {
            // Only a new factory sees what changed in Windows since the last one was made.
            _displayFactory?.Dispose();
            _displayFactory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            _refusedMonitor = 0;
        }
        _knownMonitor = monitor;
        if (monitor == _refusedMonitor) return new(GraphicsHdrState.NotSupported, false, 0, 0);
        for (uint a = 0; _displayFactory!.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success; a++)
            using (adapter)
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
                    using (output)
                    using (IDXGIOutput6? detailed = output.QueryInterfaceOrNull<IDXGIOutput6>())
                    {
                        if (detailed is null) continue;
                        OutputDescription1 found = detailed.Description1;
                        if (found.Monitor != monitor) continue;
                        return new(found.ColorSpace == WideColors ? GraphicsHdrState.Available : GraphicsHdrState.OffInWindows, false,
                            float.IsFinite(found.MaxLuminance) ? found.MaxLuminance : 0, float.IsFinite(found.MinLuminance) ? found.MinLuminance : 0);
                    }
        return new(GraphicsHdrState.NotSupported, false, 0, 0);
    }

    /// <summary>Returns false if the driver refused, and then leaves the ordinary picture in place.</summary>
    private bool ChangeWindowFormat(bool wide)
    {
        WaitForIdle();
        bool changed = Apply(wide);
        if (!changed)
        {
            _refusedMonitor = _knownMonitor;
            if (!Apply(false)) throw CreateDeviceFailure("Direct3D 12 failed to return to the ordinary picture.", _device.DeviceRemovedReason.Code);
        }
        return changed;

        bool Apply(bool next)
        {
            ReleaseRenderTargets();
            _sceneComposite?.Dispose(); _sceneComposite = null;
            _wide = next;
            var resized = _swapChain.ResizeBuffers((uint)_configuration.BufferCount, (uint)_surfaceLifecycle.Width, (uint)_surfaceLifecycle.Height, WindowFormat, _swapChainFlags);
            bool accepted = resized.Success && (AssumedDisplay is not null || SetColors(next ? WideColors : OrdinaryColors) || !next);
            if (!accepted) return false;
            CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
            if (_sceneOutput.Enabled) _sceneComposite = CreateSceneComposite();
            if (next)
            {
                _wideWithScene ??= (D3D12GraphicsPipeline)SceneFinishShaders.CreateWideOutput(this, scene: true);
                _wideInterface ??= (D3D12GraphicsPipeline)SceneFinishShaders.CreateWideOutput(this, scene: false);
            }
            Array.Clear(_frameFenceValues);
            _frameIndex = GetCurrentBackBufferIndex();
            ResetFrameMeasurements();
            return true;
        }

        bool SetColors(ColorSpaceType colors)
        {
            var support = _swapChain.CheckColorSpaceSupport(colors);
            if ((support & SwapChainColorSpaceSupportFlags.Present) == 0) return false;
            _swapChain.SetColorSpace1(colors);
            return true;
        }
    }

    private void CreateWideTarget(int width, int height)
    {
        if (!_wide) return;
        _windowTarget = _barriers!.CreateLastingTarget(_device, ResourceDescription.Texture2D(BackBufferFormat, checked((uint)width), checked((uint)height),
            mipLevels: 1, flags: ResourceFlags.AllowRenderTarget), FrameTargetUse.Present);
        _windowTarget.Name = "ForgeLine Window Picture";
        _device.CreateRenderTargetView(_windowTarget, null, PictureRtv);
        _windowDescriptor = CreateTargetView(_windowTarget, BackBufferFormat);
    }

    private void ReleaseWideTarget()
    {
        ReleaseTargetView(ref _windowDescriptor);
        _windowTarget?.Dispose();
        _windowTarget = null;
    }

    private void DisposeWideOutput()
    {
        ReleaseWideTarget();
        _wideWithScene?.Dispose(); _wideInterface?.Dispose();
        _displayFactory?.Dispose();
        _wideWithScene = _wideInterface = null;
        _displayFactory = null;
    }

    private void RecordWideOutput()
    {
        ref FrameTargetSlot picture = ref _frameSlots[_frame!.IndexOf(GameFrameTarget.Picture)];
        _barriers!.Transition(_commandList, picture.Resource!, picture.Use, FrameTargetUse.PixelShaderRead);
        picture.Use = FrameTargetUse.PixelShaderRead;
        ID3D12Resource window = _renderTargets[_frameIndex];
        _barriers.Transition(_commandList, window, FrameTargetUse.Present, FrameTargetUse.RenderTarget);
        GraphicsHdrCalibration mark = _calibration ?? default;
        ReadOnlySpan<float> constants = [_surfaceLifecycle.Width, _surfaceLifecycle.Height, _postProcessing.EdgeBlend, _postProcessing.DetailStrength,
            GraphicsHdrSettings.PaperWhite, _presentation.Hdr.InterfaceNits, WidePeakNits, 0, mark.X, mark.Y, mark.Width, mark.Height];
        var target = new CpuDescriptorHandle(_rtvHeap.GetCPUDescriptorHandleForHeapStart(), _frameIndex, _rtvDescriptorSize);
        if (_wideScene)
        {
            var finished = (D3D12WritableTexture)_finish!.Picture;
            finished.Use(_commandList, null, ResourceStates.AllShaderResource);
            DrawFullscreen(_wideWithScene!, target, _surfaceLifecycle.Width, _surfaceLifecycle.Height, constants, _windowDescriptor, finished.ReadDescriptor(null));
        }
        else DrawFullscreen(_wideInterface!, target, _surfaceLifecycle.Width, _surfaceLifecycle.Height, constants, _windowDescriptor);
        if (_wideReadback is { } readback)
        {
            _barriers.Transition(_commandList, window, FrameTargetUse.RenderTarget, FrameTargetUse.CopySource);
            _commandList.CopyTextureRegion(new TextureCopyLocation(readback, _wideFootprint), 0, 0, 0, new TextureCopyLocation(window, 0));
            _barriers.Transition(_commandList, window, FrameTargetUse.CopySource, FrameTargetUse.Present);
        }
        else _barriers.Transition(_commandList, window, FrameTargetUse.RenderTarget, FrameTargetUse.Present);
        _wideScene = false;
    }

    private ID3D12Resource? _wideReadback;
    private PlacedSubresourceFootPrint _wideFootprint;

    /// <summary>For tests: the signal for the display, with ten bits for each color from the lowest bit on.</summary>
    internal uint[] CaptureWide(GraphicsColor clear, Action<IGraphicsCommandContext>? commands)
    {
        if (!_wide) throw new InvalidOperationException("The picture has the ordinary range.");
        WaitForIdle();
        var footprints = new PlacedSubresourceFootPrint[1];
        _device.GetCopyableFootprints(_renderTargets[_frameIndex].Description, 0, 1, 0, footprints, new uint[1], new ulong[1], out ulong bytes);
        _wideFootprint = footprints[0];
        using ID3D12Resource readback = _device.CreateCommittedResource(HeapType.Readback, ResourceDescription.Buffer(bytes), ResourceStates.CopyDest);
        _wideReadback = readback;
        try { RenderFrame(clear, commands); WaitForIdle(); }
        finally { _wideReadback = null; }
        int width = _surfaceLifecycle.Width, height = _surfaceLifecycle.Height;
        var pixels = new uint[width * height];
        ReadOnlySpan<byte> data = readback.Map<byte>(0, checked((int)bytes));
        for (int y = 0; y < height; y++)
            MemoryMarshal.Cast<byte, uint>(data.Slice(checked((int)_wideFootprint.Offset) + y * (int)_wideFootprint.Footprint.RowPitch, width * 4)).CopyTo(pixels.AsSpan(y * width));
        readback.Unmap(0);
        return pixels;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);
}
