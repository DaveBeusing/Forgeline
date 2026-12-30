using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Feature = Vortice.Direct3D12.Feature;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private GraphicsPostProcessingSettings _postProcessing = GraphicsPostProcessingSettings.Neutral;
    public ulong? AvailableMemoryBudgetBytes
    {
        get
        {
            ThrowIfDisposed();
            GraphicsMemoryDiagnostics budget = CaptureMemoryBudget();
            return budget.Available && budget.LocalBudgetBytes > 0 ?
                budget.LocalBudgetBytes > budget.LocalUsageBytes ? budget.LocalBudgetBytes - budget.LocalUsageBytes : 0 : null;
        }
    }
    private bool? _supportsPostProcessing;
    private bool? _supportsSampledDepth;
    internal bool SupportsSampledDepth
    {
        get
        {
            ThrowIfDisposed();
            if (_supportsSampledDepth is { } supported) return supported;
            var depth = new FeatureDataFormatSupport { Format = Format.R32_Float };
            const FormatSupport1 required = FormatSupport1.Texture2D | FormatSupport1.ShaderLoad;
            bool available = _device.CheckFeatureSupport(Feature.FormatSupport, ref depth) &&
                (depth.Support1 & required) == required;
            _supportsSampledDepth = available;
            return available;
        }
    }
    public bool SupportsAtmosphere => SupportsPostProcessing;
    public bool SupportsPostProcessing
    {
        get
        {
            ThrowIfDisposed();
            if (_supportsPostProcessing is { } supported) return supported;
            var color = new FeatureDataFormatSupport { Format = Format.R16G16B16A16_Float };
            const FormatSupport1 colorFlags = FormatSupport1.Texture2D | FormatSupport1.RenderTarget | FormatSupport1.ShaderLoad | FormatSupport1.Blendable;
            bool available = _device.CheckFeatureSupport(Feature.FormatSupport, ref color) &&
                (color.Support1 & colorFlags) == colorFlags && SupportsSampledDepth;
            _supportsPostProcessing = available;
            return available;
        }
    }
    public GraphicsPostProcessingSettings PostProcessing { get { ThrowIfDisposed(); return _postProcessing; } }
    public void ConfigurePostProcessing(GraphicsPostProcessingSettings settings)
    {
        ThrowIfDisposed(); ThrowIfRecording(); settings.Validate();
        if (!_sceneOutput.Enabled && settings != GraphicsPostProcessingSettings.Neutral)
            throw new InvalidOperationException("Postprocessing requires linear scene output.");
        bool rebuild = settings.Temporal != _postProcessing.Temporal || settings.InSteps != _postProcessing.InSteps;
        if (!rebuild) { _postProcessing = settings; ResetFrameMeasurements(); return; }
        WaitForIdle();
        ReleaseRenderTargets();
        _sceneComposite?.Dispose(); _sceneComposite = null;
        _postProcessing = settings;
        ResetFrameMeasurements();
        try
        {
            CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
            _sceneComposite = CreateSceneComposite();
            ReconfigureTemporal();
        }
        catch (Exception exception)
        {
            ReleaseRenderTargets();
            _failure = new GraphicsDeviceException("Antialiasing configuration failed.", exception);
            throw;
        }
    }
    private GraphicsSceneOutputSettings _sceneOutput = new(false, 1, true);
    // One copy is enough: frames run one after another on one queue.
    private ID3D12Resource? _sceneTarget;
    private ID3D12Resource? _overlayDepthTarget;
    private bool ScaledScene => _sceneOutput.Enabled && _sceneOutput.ResolutionScale < 1 && !TemporalAntialiasing;
    private bool HasOverlayDepth => ScaledScene || EnlargesOverTime;
    internal bool IsWorldPass => _passState.Current == GraphicsFramePass.World;
    // What is drawn after the world was enlarged already has the size of the window.
    internal int WorldWidth => _enlarged ? _surfaceLifecycle.Width : GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Width, WorldScale);
    internal int WorldHeight => _enlarged ? _surfaceLifecycle.Height : GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Height, WorldScale);
    // Size of the finished scene, before it goes to the window.
    private int SceneWidth => EnlargesOverTime ? _surfaceLifecycle.Width : GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Width, _sceneOutput.ResolutionScale);
    private int SceneHeight => EnlargesOverTime ? _surfaceLifecycle.Height : GraphicsFramePlan.ScaledDimension(_surfaceLifecycle.Height, _sceneOutput.ResolutionScale);
    private CpuDescriptorHandle WorldDsv => _enlarged ? OverlayDsv : _dsvHeap.GetCPUDescriptorHandleForHeapStart();
    private CpuDescriptorHandle OverlayDsv => HasOverlayDepth ? new(_dsvHeap.GetCPUDescriptorHandleForHeapStart(), 1,
        _device.GetDescriptorHandleIncrementSize(DescriptorHeapType.DepthStencilView)) : _dsvHeap.GetCPUDescriptorHandleForHeapStart();
    private int _sceneDescriptor = -1;
    private int SceneDescriptor => _enlarged ? _enlargedDescriptor : _sceneDescriptor;
    private D3D12GraphicsPipeline? _sceneComposite;
    private double? _compositeCpuMilliseconds;
    private double? _recordedCompositeCpuMilliseconds;

    public GraphicsSceneOutputSettings SceneOutput
    {
        get { ThrowIfDisposed(); return _sceneOutput; }
    }

    public void ConfigureSceneOutput(GraphicsSceneOutputSettings settings)
    {
        ThrowIfDisposed();
        ThrowIfRecording();
        settings.Validate();
        if (settings.Enabled && !SupportsPostProcessing) throw new NotSupportedException("Linear scene formats are unsupported.");
        if ((_atmosphere.Enabled || _ambientOcclusion.Enabled || _sceneReflections || _postProcessing != GraphicsPostProcessingSettings.Neutral) && !settings.Enabled)
            throw new InvalidOperationException("Disable atmosphere, ambient occlusion, reflections and postprocessing before disabling linear scene composition.");
        if (settings == _sceneOutput)
            return;
        if (settings.Enabled == _sceneOutput.Enabled && settings.ResolutionScale == _sceneOutput.ResolutionScale && settings.VariableScale == _sceneOutput.VariableScale)
        {
            _sceneOutput = settings;
            ResetFrameMeasurements();
            return;
        }
        WaitForIdle();
        GraphicsSceneOutputSettings previous = _sceneOutput;
        ReleaseRenderTargets();
        _sceneComposite?.Dispose();
        _sceneComposite = null;
        _sceneOutput = settings;
        _worldScale = settings.ResolutionScale;
        ResetFrameMeasurements();
        try
        {
            if (settings.Enabled)
            {
                CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
                _sceneComposite = CreateSceneComposite();
                ReconfigureTemporal();
            }
            else CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
        }
        catch
        {
            ReleaseRenderTargets();
            _sceneOutput = previous;
            _worldScale = previous.ResolutionScale;
            try
            {
                CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
                if (previous.Enabled) { _sceneComposite = CreateSceneComposite(); ReconfigureTemporal(); }
            }
            catch (Exception recovery)
            {
                ReleaseRenderTargets();
                _failure = new GraphicsDeviceException("Scene target rollback failed.", recovery);
                throw _failure;
            }
            throw;
        }
    }

    // Follows the views of the swap-chain buffers.
    private CpuDescriptorHandle SceneRtv => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + (_enlarged ? 8 : 0), _rtvDescriptorSize);

    private CpuDescriptorHandle PictureRtv => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _wide ? _configuration.BufferCount + 9 : _frameIndex, _rtvDescriptorSize);

    private void CreateSceneViews()
    {
        if (_sceneTarget is null)
            return;
        _device.CreateRenderTargetView(_sceneTarget, null, SceneRtv);
        _sceneDescriptor = _shaderResourceDescriptors.Allocate();
        _device.CreateShaderResourceView(_sceneTarget, new ShaderResourceViewDescription
        {
            Format = Format.R16G16B16A16_Float,
            ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Texture2D,
            Shader4ComponentMapping = ShaderComponentMapping.Default,
            Texture2D = new Texture2DShaderResourceView { MipLevels = 1 }
        }, new CpuDescriptorHandle(_shaderResourceHeap.GetCPUDescriptorHandleForHeapStart(), _sceneDescriptor,
            _shaderResourceDescriptorSize));
        _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
    }

    private void ReleaseSceneViews()
    {
        if (_sceneDescriptor >= 0)
            _shaderResourceDescriptors.Release(_sceneDescriptor);
        _sceneDescriptor = -1;
    }

    private D3D12GraphicsPipeline CreateSceneComposite()
    {
        CreateFinishSteps();
        return (D3D12GraphicsPipeline)SceneCompositeShader.CreatePipeline(this);
    }

    private void ComposeScene(D3D12GraphicsCommandContext context)
    {
        _recordedCompositeCpuMilliseconds = null;
        if (!_sceneOutput.Enabled)
            return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        RecordTemporalBlend();
        RecordPreCompositionCapture();
        if (!TemporalAntialiasing) RecordAmbientOcclusion();
        bool inSteps = _finish is not null && !RecordsFrameEvidence;
        if (inSteps) RecordFinishSteps(context);
        EnterFramePass(GameFramePass.Composition);
        if (ScaledScene)
        {
            // The composition also fills the depth of the overlay, in memory that another target may have used before.
            _ = DeclaredTarget(GameFrameTarget.OverlayDepth);
            _commandList.ClearDepthStencilView(OverlayDsv, ClearFlags.Depth, GraphicsDepth.Background, 0);
        }
        _commandList.OMSetRenderTargets(PictureRtv, ScaledScene ? OverlayDsv : null);
        _commandList.RSSetViewport(0, 0, _surfaceLifecycle.Width, _surfaceLifecycle.Height);
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, _surfaceLifecycle.Width, _surfaceLifecycle.Height));
        _wideScene = _wide && inSteps;
        if (inSteps) DrawFinishedPicture();
        else DrawSinglePass();
        RecordPreOverlayCapture();
        _recordedCompositeCpuMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void DrawSinglePass()
    {
        UseResource(_sceneComposite!.Lifetime);
        _commandList.SetGraphicsRootSignature(_sceneComposite.RootSignature);
        _commandList.SetPipelineState(_sceneComposite.PipelineState);
        _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _commandList.SetDescriptorHeaps(_shaderResourceHeap);
        _commandList.SetGraphicsRootDescriptorTable(1, new GpuDescriptorHandle(
            _shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(), SceneDescriptor, _shaderResourceDescriptorSize));
        bool occlusion = _ambientOcclusion.Enabled && !TemporalAntialiasing;
        if (occlusion)
            _commandList.SetGraphicsRootDescriptorTable(3, new GpuDescriptorHandle(
                _shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(), _occlusionDescriptor, _shaderResourceDescriptorSize));
        if (_atmosphere.Enabled || occlusion || ScaledScene)
        {
            _commandList.SetGraphicsRootDescriptorTable(2, new GpuDescriptorHandle(
                _shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(), DepthDescriptor, _shaderResourceDescriptorSize));
        }
        Span<float> constants = stackalloc float[SceneCompositeShader.ConstantCount];
        WriteAtmosphereConstants(constants);
        Span<float> look = stackalloc float[12];
        WriteLookConstants(look);
        look[..4].CopyTo(constants[32..]); look[4..].CopyTo(constants[40..]);
        constants[36] = _postProcessing.EdgeBlend;
        constants[37] = _surfaceLifecycle.Width; constants[38] = _surfaceLifecycle.Height; constants[39] = _postProcessing.Sharpening;
        RecordCaptureInput(System.Runtime.InteropServices.MemoryMarshal.AsBytes(constants));
        _commandList.SetGraphicsRoot32BitConstants(0, constants);
        _commandList.DrawInstanced(3, 1, 0, 0);
    }
}
