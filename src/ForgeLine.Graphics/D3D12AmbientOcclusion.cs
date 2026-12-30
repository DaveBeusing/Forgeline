using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private GraphicsAmbientOcclusionSettings _ambientOcclusion;
    private GraphicsAmbientOcclusionView? _ambientOcclusionView;
    private D3D12GraphicsPipeline? _occlusionSearch, _occlusionSmoothing;
    private ID3D12Resource? _occlusionSearchTarget, _occlusionTarget;
    private int _occlusionSearchDescriptor = -1, _occlusionDescriptor = -1;
    private bool _recordedOcclusion, _submittedOcclusion;

    public bool SupportsAmbientOcclusion => SupportsPostProcessing;
    public GraphicsAmbientOcclusionSettings AmbientOcclusion { get { ThrowIfDisposed(); return _ambientOcclusion; } }

    public void ConfigureAmbientOcclusion(GraphicsAmbientOcclusionSettings settings)
    {
        ThrowIfDisposed(); ThrowIfRecording(); settings.Validate();
        if (settings == _ambientOcclusion) return;
        if (settings.Enabled && !_sceneOutput.Enabled)
            throw new InvalidOperationException("Ambient occlusion requires linear scene composition.");
        WaitForIdle();
        ReleaseRenderTargets(); ReleaseOcclusionPipelines();
        _sceneComposite?.Dispose(); _sceneComposite = null;
        _ambientOcclusion = settings;
        _submittedOcclusion = false;
        ResetFrameMeasurements();
        try
        {
            CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
            if (settings.Enabled)
            {
                _occlusionSearch = (D3D12GraphicsPipeline)AmbientOcclusionShaders.CreateSearch(this);
                _occlusionSmoothing = (D3D12GraphicsPipeline)AmbientOcclusionShaders.CreateSmoothing(this);
            }
            if (_sceneOutput.Enabled) _sceneComposite = CreateSceneComposite();
            ReconfigureTemporal();
        }
        catch (Exception exception)
        {
            ReleaseRenderTargets(); ReleaseOcclusionPipelines();
            _failure = new GraphicsDeviceException("Ambient occlusion configuration failed.", exception);
            throw;
        }
    }

    internal void SetAmbientOcclusionView(GraphicsAmbientOcclusionView view)
    {
        ValidateRecording(); view.Validate();
        if (!_ambientOcclusion.Enabled || _passState.Current != GraphicsFramePass.World || _worldDrawRecorded || _shadowRecording)
            throw new InvalidOperationException("Set the occlusion camera before world submission.");
        _ambientOcclusionView = view;
    }

    private GraphicsAmbientOcclusionDiagnostics OcclusionDiagnostics => new(_ambientOcclusion.Quality, _submittedOcclusion,
        _frame is { } frame && _ambientOcclusion.Enabled ? frame.OcclusionBytes : 0);

    /// <summary>Fills the occlusion target. Without a camera nothing is darkened.</summary>
    private void RecordAmbientOcclusion()
    {
        _recordedOcclusion = false;
        if (!_ambientOcclusion.Enabled) return;
        EnterFramePass(GameFramePass.OcclusionSearch);
        _ = DeclaredTarget(GameFrameTarget.OcclusionSearch);
        _commandList.ClearRenderTargetView(OcclusionRtv(0), OcclusionClear);
        Span<float> constants = stackalloc float[AmbientOcclusionShaders.SmoothingConstantCount];
        if (_ambientOcclusionView is { } view)
        {
            constants[0] = view.Focal.X; constants[1] = view.Focal.Y; constants[2] = view.DepthRange.X; constants[3] = view.DepthRange.Y;
            constants[4] = view.Radius; constants[5] = view.Radius * view.Focal.Y * WorldHeight / 2;
            constants[6] = WorldWidth; constants[7] = WorldHeight;
            constants[8] = view.ToLight.X; constants[9] = view.ToLight.Y; constants[10] = view.ToLight.Z;
            RecordCaptureInput(MemoryMarshal.AsBytes(constants));
            DrawFullscreen(_occlusionSearch!, OcclusionRtv(0), HalfOf(WorldWidth), HalfOf(WorldHeight), constants[..AmbientOcclusionShaders.ConstantCount], DepthDescriptor);
            _recordedOcclusion = true;
        }
        EnterFramePass(GameFramePass.OcclusionSmoothing);
        _ = DeclaredTarget(GameFrameTarget.Occlusion);
        _commandList.ClearRenderTargetView(OcclusionRtv(1), OcclusionClear);
        if (_recordedOcclusion)
            DrawFullscreen(_occlusionSmoothing!, OcclusionRtv(1), WorldWidth, WorldHeight,
                _ambientOcclusion.ContactShadows ? constants : constants[..AmbientOcclusionShaders.ConstantCount], DepthDescriptor, _occlusionSearchDescriptor);
    }

    private void DrawFullscreen(D3D12GraphicsPipeline pipeline, CpuDescriptorHandle target, int width, int height, ReadOnlySpan<float> constants, params ReadOnlySpan<int> textures) =>
        DrawFullscreen(pipeline, target, null, width, height, constants, textures);

    private void DrawFullscreen(D3D12GraphicsPipeline pipeline, CpuDescriptorHandle target, CpuDescriptorHandle? depth, int width, int height, ReadOnlySpan<float> constants, params ReadOnlySpan<int> textures)
    {
        _commandList.OMSetRenderTargets(target, depth);
        _commandList.RSSetViewport(0, 0, width, height);
        _commandList.RSSetScissorRect(Vortice.Mathematics.RectI.FromLTRB(0, 0, width, height));
        UseResource(pipeline.Lifetime);
        _commandList.SetGraphicsRootSignature(pipeline.RootSignature);
        _commandList.SetPipelineState(pipeline.PipelineState);
        _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _commandList.SetDescriptorHeaps(_shaderResourceHeap);
        for (int i = 0; i < textures.Length; i++)
            _commandList.SetGraphicsRootDescriptorTable(checked((uint)(1 + i)), new GpuDescriptorHandle(
                _shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(), textures[i], _shaderResourceDescriptorSize));
        _commandList.SetGraphicsRoot32BitConstants(0, constants);
        _commandList.DrawInstanced(3, 1, 0, 0);
    }

    private static Vortice.Mathematics.Color4 OcclusionClear => new(1, 1, 1, 1);
    private static int HalfOf(int size) => (size + 1) / 2;

    // The views follow the one of the scene.
    private CpuDescriptorHandle OcclusionRtv(int target) => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + 1 + target, _rtvDescriptorSize);

    private void CreateOcclusionViews()
    {
        if (!_ambientOcclusion.Enabled) return;
        _device.CreateRenderTargetView(_occlusionSearchTarget!, null, OcclusionRtv(0));
        _device.CreateRenderTargetView(_occlusionTarget!, null, OcclusionRtv(1));
        _occlusionSearchDescriptor = CreateTargetView(_occlusionSearchTarget!, Format.R16G16_Float);
        _occlusionDescriptor = _ambientOcclusion.ContactShadows ? CreateTargetView(_occlusionTarget!, Format.R8G8_UNorm)
            // Without contact shadows the second channel reads as one: all of the sunlight arrives.
            : CreateTargetView(_occlusionTarget!, Format.R8_UNorm, OnlyFirstChannel);
    }

    private static uint OnlyFirstChannel => ShaderComponentMapping.Encode(ShaderComponentMappingSource.FromMemoryComponent0,
        ShaderComponentMappingSource.ForceValue1, ShaderComponentMappingSource.ForceValue1, ShaderComponentMappingSource.ForceValue1);

    private int CreateTargetView(ID3D12Resource target, Format format, uint? mapping = null)
    {
        int descriptor = _shaderResourceDescriptors.Allocate();
        _device.CreateShaderResourceView(target, new ShaderResourceViewDescription
        {
            Format = format, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Texture2D,
            Shader4ComponentMapping = mapping ?? ShaderComponentMapping.Default,
            Texture2D = new Texture2DShaderResourceView { MipLevels = 1 }
        }, new CpuDescriptorHandle(_shaderResourceHeap.GetCPUDescriptorHandleForHeapStart(), descriptor, _shaderResourceDescriptorSize));
        _workDescriptors++;
        _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
        return descriptor;
    }

    private void ReleaseOcclusionViews()
    {
        ReleaseTargetView(ref _occlusionSearchDescriptor);
        ReleaseTargetView(ref _occlusionDescriptor);
    }

    private void ReleaseTargetView(ref int descriptor)
    {
        if (descriptor < 0) return;
        _shaderResourceDescriptors.Release(descriptor);
        _workDescriptors--;
        descriptor = -1;
    }

    private void ReleaseOcclusionPipelines()
    {
        _occlusionSearch?.Dispose(); _occlusionSmoothing?.Dispose();
        _occlusionSearch = _occlusionSmoothing = null;
    }
}
