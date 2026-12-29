using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Feature = Vortice.Direct3D12.Feature;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    /// <summary>Numbers per frame that every shadow receiver reads: one matrix, four views, limits and layout.</summary>
    internal const int ShadowFrameWords = 40;
    private GraphicsDirectionalShadowSettings _directionalShadows;
    // One copy is enough: frames run one after another on one queue.
    private ID3D12Resource? _shadowTarget;
    private ID3D12Resource[]? _shadowConstants;
    private int _shadowDescriptor = -1;
    private ID3D12DescriptorHeap? _shadowDsvHeap;
    private ID3D12QueryHeap? _shadowQueries;
    private ID3D12Resource? _shadowReadback;
    private bool[]? _shadowSamples;
    private bool _shadowRecording;
    private bool _shadowRecorded;
    private int _shadowCascadeCount;
    private bool _worldDrawRecorded;
    private int _constantOffset;
    private int _shadowDraws;
    private int _shadowCasters;
    private int _submittedShadowDraws;
    private int _submittedShadowCasters;
    private double? _submittedShadowCpu;
    private long _shadowStarted;
    private double? _shadowCpu;
    private double? _shadowGpu;
    private ulong _shadowGpuFence;
    private bool? _supportsDirectionalShadows;
    public bool SupportsDirectionalShadows
    {
        get
        {
            ThrowIfDisposed();
            if (_supportsDirectionalShadows is { } supported) return supported;
            var depth = new FeatureDataFormatSupport { Format = Format.D32_Float };
            bool available = _device.CheckFeatureSupport(Feature.FormatSupport, ref depth) &&
                (depth.Support1 & FormatSupport1.DepthStencil) != 0 && SupportsSampledDepth;
            _supportsDirectionalShadows = available;
            return available;
        }
    }

    public GraphicsDirectionalShadowSettings DirectionalShadows
    {
        get { ThrowIfDisposed(); return _directionalShadows; }
    }

    public void ConfigureDirectionalShadows(GraphicsDirectionalShadowSettings settings)
    {
        ThrowIfDisposed();
        ThrowIfRecording();
        settings.Validate();
        if (settings.Enabled && !SupportsDirectionalShadows)
            throw new NotSupportedException("Directional shadows require depth-stencil and shader-readable R32 formats.");
        if (settings == _directionalShadows) return;
        WaitForIdle();
        ReleaseRenderTargets();
        ReleaseDirectionalShadows();
        _directionalShadows = settings;
        if (!settings.Enabled) ConfigureLocalLights(default);
        _shadowCpu = _shadowGpu = null;
        _shadowDraws = _shadowCasters = 0;
        _submittedShadowDraws = _submittedShadowCasters = 0;
        _submittedShadowCpu = null;
        _shadowGpuFence = 0;
        if (!settings.Enabled)
        {
            RestoreTargetsWithoutShadows(null);
            return;
        }
        int count = _configuration.BufferCount;
        _shadowConstants = new ID3D12Resource[count];
        _shadowSamples = new bool[count];
        try
        {
            _shadowDsvHeap = _device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.DepthStencilView, 2));
            CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
            for (int i = 0; i < count; i++)
            {
                // Slot zero holds shadow frame data; subsequent aligned slots hold per-draw b0 constants.
                _shadowConstants[i] = _device.CreateCommittedResource(HeapType.Upload,
                    ResourceDescription.Buffer(GraphicsDirectionalShadowSettings.ConstantArenaBytesPerFrame), ResourceStates.GenericRead);
                _shadowConstants[i].Name = $"ForgeLine Shadow Frame Constants {i}";
            }
            if (_timestampFrequency != 0)
            {
                _shadowQueries = _device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, checked((uint)count * 2)));
                _shadowReadback = _device.CreateCommittedResource(HeapType.Readback, ResourceDescription.Buffer(checked((ulong)count * 16)), ResourceStates.CopyDest);
            }
        }
        catch (Exception exception)
        {
            ReleaseRenderTargets();
            ReleaseDirectionalShadows();
            _directionalShadows = default;
            RestoreTargetsWithoutShadows(exception);
            throw;
        }
    }

    private void RestoreTargetsWithoutShadows(Exception? cause)
    {
        try { CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height); }
        catch (Exception exception)
        {
            ReleaseRenderTargets();
            _failure = new GraphicsDeviceException("Shadow target rollback failed.", cause ?? exception);
            throw _failure;
        }
    }

    private void CreateShadowViews()
    {
        if (_shadowTarget is null) return;
        _device.CreateDepthStencilView(_shadowTarget, new DepthStencilViewDescription
        { Format = Format.D32_Float, ViewDimension = DepthStencilViewDimension.Texture2D }, ShadowDsv);
        _shadowDescriptor = _shaderResourceDescriptors.Allocate();
        _device.CreateShaderResourceView(_shadowTarget, new ShaderResourceViewDescription
        {
            Format = Format.R32_Float, ViewDimension = ShaderResourceViewDimension.Texture2D,
            Shader4ComponentMapping = ShaderComponentMapping.Default,
            Texture2D = new Texture2DShaderResourceView { MipLevels = 1 }
        }, new CpuDescriptorHandle(_shaderResourceHeap.GetCPUDescriptorHandleForHeapStart(), _shadowDescriptor, _shaderResourceDescriptorSize));
        _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
    }

    private void ReleaseShadowViews()
    {
        if (_shadowDescriptor >= 0) _shaderResourceDescriptors.Release(_shadowDescriptor);
        _shadowDescriptor = -1;
    }

    private CpuDescriptorHandle ShadowDsv => _shadowDsvHeap!.GetCPUDescriptorHandleForHeapStart();

    private void ReleaseDirectionalShadows()
    {
        ReleaseKeptShadows();
        if (_shadowConstants is not null)
            foreach (ID3D12Resource? constants in _shadowConstants) constants?.Dispose();
        _shadowConstants = null;
        _shadowDsvHeap?.Dispose();
        _shadowDsvHeap = null;
        _shadowQueries?.Dispose();
        _shadowQueries = null;
        _shadowReadback?.Dispose();
        _shadowReadback = null;
        _shadowSamples = null;
    }

    internal void BeginDirectionalShadowPass(in GraphicsShadowCascades cascades)
    {
        ValidateRecording();
        if (!_directionalShadows.Enabled || _shadowRecorded || _shadowRecording || _worldDrawRecorded || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("An enabled shadow pass must precede all world and overlay draws exactly once.");
        cascades.Validate();
        if (cascades.Count > _directionalShadows.CascadeCount) throw new ArgumentException("The quality profile has fewer shadow views.", nameof(cascades));
        for (int i = 0; i < cascades.Count; i++)
            if (cascades[i].Radius > _directionalShadows.MaximumRadius || cascades[i].DepthRange > _directionalShadows.MaximumDepthRange)
                throw new ArgumentException("Shadow frame coverage exceeds the selected quality profile.", nameof(cascades));
        _shadowRecording = true;
        _shadowRecorded = true;
        _keptShadowSelected = _keptShadowsUsed = false;
        _shadowCascadeCount = cascades.Count;
        _shadowStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        Span<float> data = stackalloc float[ShadowFrameWords];
        WriteShadowFrame(cascades, data);
        data.CopyTo(_shadowFrame);
        _shadowConstants![_frameIndex].SetData<float>(data);
        RecordCaptureInput(MemoryMarshal.AsBytes(data));
        ClearLocalLights();
        ClearClouds();
        EnterFramePass(GameFramePass.Shadows);
        _ = DeclaredTarget(GameFrameTarget.Shadows);
        if (_shadowQueries is not null)
            _commandList.EndQuery(_shadowQueries, QueryType.Timestamp, checked((uint)_frameIndex * 2));
        _commandList.OMSetRenderTargets(Array.Empty<CpuDescriptorHandle>(), ShadowDsv);
        _commandList.ClearDepthStencilView(ShadowDsv, ClearFlags.Depth, 1, 0);
        SetShadowViewport(0);
    }

    internal void SelectShadowCascade(int cascade)
    {
        ValidateRecording();
        if (!_shadowRecording) throw new InvalidOperationException("No directional shadow pass is active.");
        if (_keptShadowSelected) throw new InvalidOperationException("The kept shadows have to be used first.");
        if ((uint)cascade >= (uint)_shadowCascadeCount) throw new ArgumentOutOfRangeException(nameof(cascade));
        SetShadowViewport(cascade);
        MarkTiming(GraphicsTimingPass.TerrainShadows);
    }

    private void SetShadowViewport(int cascade)
    {
        int size = _directionalShadows.Resolution, left = cascade * size;
        _commandList.RSSetViewport(left, 0, size, size);
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(left, 0, left + size, size));
    }

    // The layout matches the cbuffer in DirectionalShadow.hlsli.
    private void WriteShadowFrame(in GraphicsShadowCascades cascades, Span<float> data)
    {
        data.Clear();
        GraphicsDirectionalShadowFrame first = cascades[0];
        Matrix4x4 matrix = first.ViewProjection;
        MemoryMarshal.Cast<float, Matrix4x4>(data[..16])[0] = matrix;
        for (int i = 0; i < cascades.Count; i++)
        {
            Vector3 fromFirst = cascades.FromFirst(i);
            data[16 + i * 4] = fromFirst.X; data[17 + i * 4] = fromFirst.Y; data[18 + i * 4] = fromFirst.Z;
            data[19 + i * 4] = 2 * cascades[i].Radius / _directionalShadows.Resolution;
        }
        data[32] = _directionalShadows.Resolution; data[33] = first.DepthRange; data[35] = first.Strength;
        // Ambient occlusion darkens the same places from more directions. Both together only cost contrast.
        data[34] = _ambientOcclusion.Enabled ? 0 : first.ContactStrength;
        data[36] = cascades.Count; data[37] = _directionalShadows.FilterRadius;
        data[38] = GraphicsShadowCascades.BlendStart; data[39] = GraphicsShadowCascades.BlendEnd;
    }

    internal void EndDirectionalShadowPass()
    {
        ValidateRecording();
        if (!_shadowRecording) throw new InvalidOperationException("No directional shadow pass is active.");
        if (_keptShadowSelected) throw new InvalidOperationException("The kept shadows have to be used first.");
        RecordShadowCapture();
        if (_shadowQueries is not null)
        {
            uint query = checked((uint)_frameIndex * 2);
            _commandList.EndQuery(_shadowQueries, QueryType.Timestamp, query + 1);
            _commandList.ResolveQueryData(_shadowQueries, QueryType.Timestamp, query, 2, _shadowReadback!, checked((ulong)_frameIndex * 16));
            _shadowSamples![_frameIndex] = true;
        }
        _commandList.OMSetRenderTargets(_sceneOutput.Enabled ? SceneRtv :
            new CpuDescriptorHandle(_rtvHeap.GetCPUDescriptorHandleForHeapStart(), _frameIndex, _rtvDescriptorSize), _dsvHeap.GetCPUDescriptorHandleForHeapStart());
        SetWorldViewport();
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, WorldWidth, WorldHeight));
        EnterFramePass(GameFramePass.World);
        _shadowRecording = false;
        _shadowCpu = System.Diagnostics.Stopwatch.GetElapsedTime(_shadowStarted).TotalMilliseconds;
    }

    internal void BindDirectionalShadowReceiver(D3D12GraphicsPipeline pipeline)
    {
        if (!_shadowRecorded || _shadowRecording || !_directionalShadows.Enabled || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Shadow receivers require a completed shadow pass in the same frame.");
        uint root = checked((uint)(1 + pipeline.Description.PixelTextureCount));
        _commandList.SetGraphicsRootConstantBufferView(root, _shadowConstants![_frameIndex].GPUVirtualAddress);
        _commandList.SetDescriptorHeaps(_shaderResourceHeap);
        _commandList.SetGraphicsRootDescriptorTable(root + 1, new GpuDescriptorHandle(_shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(),
            _shadowDescriptor, _shaderResourceDescriptorSize));
    }

    internal void SetBufferedVertexConstants(ReadOnlySpan<float> values)
    {
        if (_shadowConstants is null || _constantOffset >= 4096 * 256)
            throw new InvalidOperationException("The bounded shadow frame constant arena is unavailable or exhausted.");
        _shadowConstants[_frameIndex].SetData(values, _constantOffset);
        _commandList.SetGraphicsRootConstantBufferView(0, _shadowConstants[_frameIndex].GPUVirtualAddress + checked((ulong)_constantOffset));
        _constantOffset += 256;
    }

    // A kept view may be drawn twice in one frame: what stays and what moves.
    private int MostShadowDraws => (CanKeepShadows ? 2 : 1) * _directionalShadows.MaximumDraws * _shadowCascadeCount;
    private int MostShadowCasters => (CanKeepShadows ? 2 * GraphicsDirectionalShadowSettings.KeptShare : 1) * _directionalShadows.MaximumCasters * _shadowCascadeCount;

    internal void RecordDirectionalShadowDraw(int instances)
    {
        if (_particleRecorded && !_particleRecording && _passState.Current == GraphicsFramePass.World)
            throw new InvalidOperationException("Opaque world draws must precede particle submission.");
        if (_motionRecording) return;
        if (!_shadowRecording)
        {
            if (!_worldDrawRecorded && !_shadowRecorded && !_particleRecording && _passState.Current == GraphicsFramePass.World) EnterFramePass(GameFramePass.World);
            _worldDrawRecorded = true;
            return;
        }
        if (_shadowDraws >= MostShadowDraws ||
            instances > MostShadowCasters - _shadowCasters)
            throw new InvalidOperationException("Directional shadow submissions exceed the selected quality budget.");
        _shadowDraws++;
        _shadowCasters += instances;
    }

    private void ReadCompletedShadowTiming(int frameIndex)
    {
        if (_shadowSamples is null || !_shadowSamples[frameIndex] || _shadowReadback is null) return;
        ulong fence = _frameFenceValues[frameIndex];
        if (fence > _shadowGpuFence)
        {
            ulong start = _shadowReadback.GetData<ulong>(frameIndex * 16);
            ulong end = _shadowReadback.GetData<ulong>(frameIndex * 16 + 8);
            _shadowGpu = end >= start ? (end - start) * 1000.0 / _timestampFrequency : null;
            _shadowGpuFence = fence;
        }
        _shadowSamples[frameIndex] = false;
    }

    private GraphicsDirectionalShadowDiagnostics ShadowDiagnostics => new(_directionalShadows.Quality, _directionalShadows.Resolution,
        _directionalShadows.CascadeCount, _directionalShadows.PayloadBytes,
        _directionalShadows.Enabled ? 1 : 0, _submittedShadowDraws, _submittedShadowCasters, _submittedShadowCpu, _shadowGpuFence, _shadowGpu)
    {
        CpuSubmission = _cpuTimingSubmission,
        ConstantUploadBytes = _directionalShadows.Enabled ? (long)_configuration.BufferCount * 256 * 4096 : 0
    };

    private void PublishDirectionalShadowSubmission()
    {
        _submittedShadowDraws = _shadowDraws;
        _submittedBackgroundDrawCalls = _backgroundDrawCalls;
        _submittedShadowCasters = _shadowCasters;
        _submittedShadowCpu = _shadowCpu;
        _submittedLocalLights = _localLightCount;
        _submittedLightShadows = _lightShadowCount;
    }
}
