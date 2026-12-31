using System.Runtime.InteropServices;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // The view and the count follow the shadow frame in the same constants. Lights and lists have a buffer of their own.
    private const int LocalLightOffset = ShadowFrameWords * sizeof(float);
    private GraphicsLocalLightSettings _localLights;
    private IGraphicsComputePipeline? _localLightPipeline;
    private D3D12GraphicsBuffer? _localLightLists;
    // What the processor writes. A frame whose evidence is recorded cannot compute, so it needs room for the clusters too.
    private D3D12GraphicsBuffer?[]? _localLightUploads, _localLightCompleteLists;
    private D3D12GraphicsBuffer? _boundLocalLights;
    private byte[] _localLightBytes = [];
    private int _submittedLocalLights, _localLightCount;
    private int _submittedLightShadows, _lightShadowCount;
    private int _submittedMarks, _markCount;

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
        if (settings.HasLists && !_directionalShadows.Enabled)
            throw new NotSupportedException("Local lights use the directional shadow receiver binding and need shadows enabled.");
        if (settings == _localLights) return;
        WaitForIdle();
        _submittedLocalLights = _submittedLightShadows = _submittedMarks = 0;
        if (!settings.HasLists) ReleaseLocalLights();
        else if (_localLightLists is null)
        {
            try
            {
                _localLightPipeline = LocalLightClusters.CreatePipeline(this);
                _localLightLists = (D3D12GraphicsBuffer)CreateBuffer(new(GraphicsLocalLightFrame.ByteCount) { Writable = true });
                _localLightUploads = new D3D12GraphicsBuffer?[_configuration.BufferCount];
                for (int i = 0; i < _localLightUploads.Length; i++)
                    _localLightUploads[i] = (D3D12GraphicsBuffer)CreateBuffer(new(GraphicsLocalLightFrame.UploadBytes, GraphicsBufferMemory.Upload));
                _localLightBytes = new byte[GraphicsLocalLightFrame.UploadBytes];
            }
            catch { ReleaseLocalLights(); throw; }
        }
        _localLights = settings;
    }

    private void ReleaseLocalLights()
    {
        _localLights = default;
        _boundLocalLights = null;
        foreach (D3D12GraphicsBuffer? buffer in _localLightUploads ?? []) buffer?.Dispose();
        foreach (D3D12GraphicsBuffer? buffer in _localLightCompleteLists ?? []) buffer?.Dispose();
        _localLightUploads = _localLightCompleteLists = null;
        _localLightLists?.Dispose();
        _localLightLists = null;
        _localLightPipeline?.Dispose();
        _localLightPipeline = null;
        _localLightBytes = [];
    }

    // A frame without lights must not read the lights of an older frame.
    private void ClearLocalLights()
    {
        _localLightCount = _lightShadowCount = _markCount = 0;
        _boundLocalLights = _localLightLists;
        if (_localLights.HasLists) _shadowConstants![_frameIndex].SetData<float>(stackalloc float[GraphicsLocalLightFrame.HeaderBytes / 4], LocalLightOffset);
    }

    internal void SetLocalLights(D3D12GraphicsCommandContext context, GraphicsLocalLightFrame frame)
    {
        ValidateRecording();
        if (!_localLights.HasLists || !_shadowRecorded || _shadowRecording || _worldDrawRecorded || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Local lights follow the shadow pass and precede all world draws.");
        if (frame.Count > _localLights.Capacity || frame.Marks.Count > _localLights.Marks || frame.ShadowCount > _localLights.Shadows)
            throw new ArgumentException("Local lights exceed the selected quality limit.", nameof(frame));
        Span<float> header = stackalloc float[GraphicsLocalLightFrame.HeaderBytes / 4];
        frame.WriteHeader(header);
        header.CopyTo(_localLightHeader);
        _shadowConstants![_frameIndex].SetData<float>(header, LocalLightOffset);
        RecordCaptureInput(MemoryMarshal.AsBytes(header));
        _localLightCount = frame.Count;
        _lightShadowCount = frame.ShadowCount;
        _markCount = frame.Marks.Count;
        if (frame.Count == 0 && !frame.Marks.Any) return;
        frame.WriteLists(_localLightBytes);
        if (RecordsFrameEvidence)
        {
            _localLightCompleteLists ??= new D3D12GraphicsBuffer?[_configuration.BufferCount];
            D3D12GraphicsBuffer complete = _localLightCompleteLists[_frameIndex] ??=
                (D3D12GraphicsBuffer)CreateBuffer(new(GraphicsLocalLightFrame.ByteCount, GraphicsBufferMemory.Upload));
            var clusters = new uint[GraphicsLocalLightFrame.ClusterBytes / 4];
            complete.SetData<byte>(_localLightBytes);
            frame.WriteClusters(clusters);
            complete.SetData<uint>(clusters, GraphicsLocalLightFrame.UploadBytes);
            frame.WriteMarkClusters(clusters);
            complete.SetData<uint>(clusters, GraphicsLocalLightFrame.UploadBytes + GraphicsLocalLightFrame.ClusterBytes);
            _boundLocalLights = complete;
            return;
        }
        D3D12GraphicsBuffer upload = _localLightUploads![_frameIndex]!, lists = _localLightLists!;
        upload.SetData<byte>(_localLightBytes);
        context.ClearBuffer(lists);
        context.CopyBuffer(upload, lists, GraphicsLocalLightFrame.UploadBytes);
        context.SetComputePipeline(_localLightPipeline!);
        Span<float> list = stackalloc float[GraphicsLocalLightFrame.DispatchBytes / 4];
        for (int marks = 0; marks < 2; marks++)
        {
            int count = marks == 0 ? frame.Count : frame.Marks.Count;
            if (count == 0) continue;
            frame.WriteDispatch(list, marks == 1);
            context.SetComputeConstants(MemoryMarshal.Cast<float, uint>(list));
            context.SetComputeWritableBuffer(0, lists);
            context.Dispatch((count + LocalLightClusters.GroupSize - 1) / LocalLightClusters.GroupSize);
        }
        lists.UseForReading(_commandList);
        _boundLocalLights = lists;
    }

    internal void BindLocalLights(D3D12GraphicsPipeline pipeline)
    {
        GraphicsPipelineDescription description = pipeline.Description;
        if (!_localLights.HasLists || !_shadowRecorded || _shadowRecording || description.SceneDepthReceiver && !_particleRecording)
            throw new InvalidOperationException("Receivers of local lights require a completed shadow pass in the same frame.");
        uint root = checked((uint)((description.VertexRootConstantCount > 0 ? 1 : 0) + description.PixelTextureCount +
            (description.DirectionalShadowReceiver ? 2 : 1) + (description.SceneColorReceiver ? 1 : 0)));
        if (description.SceneDepthReceiver) _commandList.SetGraphicsRootConstantBufferView(root++, _shadowConstants![_frameIndex].GPUVirtualAddress);
        UseResource(_boundLocalLights!.Lifetime);
        _boundLocalLights.UseForReading(_commandList);
        _commandList.SetGraphicsRootShaderResourceView(root, _boundLocalLights.Resource.GPUVirtualAddress);
    }
}
