using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // While the camera moves, a new picture counts for a tenth. While it rests, the share falls until the picture stands still.
    private const int MovingFrames = 9, RestingFrames = 31;
    private readonly ID3D12Resource?[] _historyTargets = new ID3D12Resource?[2];
    private readonly FrameTargetUse[] _historyUses = new FrameTargetUse[2];
    private readonly int[] _historyDescriptors = [-1, -1];
    private ID3D12Resource? _motionTarget;
    private int _motionDescriptor = -1;
    private D3D12GraphicsPipeline? _temporalBlend, _temporalCopy;
    private GraphicsTemporalView? _temporalView, _earlierTemporalView;
    private Vector2 _worldShift;
    private int _newestHistory, _historyFrames, _shiftedFrames;
    private long _historyResets;
    private bool _motionRecording, _motionRecorded, _temporalRecorded, _submittedTemporal;

    public bool TemporalAntialiasing => _sceneOutput.Enabled && _postProcessing.Temporal;

    private GraphicsTemporalDiagnostics TemporalDiagnostics => new(TemporalAntialiasing, _submittedTemporal, _historyFrames, _historyResets,
        TemporalAntialiasing && _frame is { } frame ? frame.TemporalBytes : 0);

    /// <summary>Starts over, for example after a jump of the camera.</summary>
    private void ForgetHistory()
    {
        if (_historyFrames > 0) _historyResets++;
        _historyFrames = 0;
        _earlierTemporalView = null;
    }

    internal void SetTemporalView(GraphicsTemporalView view)
    {
        ValidateRecording(); view.Validate();
        if (!TemporalAntialiasing || _passState.Current != GraphicsFramePass.World || _worldDrawRecorded || _shadowRecording)
            throw new InvalidOperationException("Set the temporal camera before world submission.");
        if (_earlierTemporalView is { } earlier && view.IsCutFrom(earlier)) ForgetHistory();
        _temporalView = view;
        // Moving the viewport by less than a pixel shifts everything alike, and no renderer has to know about it.
        _worldShift = GraphicsTemporalView.ShiftOf(_shiftedFrames);
        SetWorldViewport();
    }

    private void SetWorldViewport() => _commandList.RSSetViewport(_worldShift.X, _worldShift.Y, WorldWidth, WorldHeight);

    /// <summary>Lets renderers write how far their moving objects went on the screen.</summary>
    internal GraphicsMotionCamera? BeginMotionPass()
    {
        ValidateRecording();
        if (_temporalView is not { } view || _earlierTemporalView is not { } earlier) return null;
        if (_shadowRecording || _motionRecording || _motionRecorded || _particleRecorded || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Motion follows the opaque world and comes before particles.");
        OpenMotion();
        _motionRecording = true;
        return new(view.ViewProjection, earlier.ViewProjection);
    }

    internal void EndMotionPass()
    {
        ValidateRecording();
        if (!_motionRecording) throw new InvalidOperationException("No motion submission is active.");
        _motionRecording = false;
        _commandList.OMSetRenderTargets(SceneRtv, _dsvHeap.GetCPUDescriptorHandleForHeapStart());
    }

    private void OpenMotion()
    {
        EnterFramePass(GameFramePass.Motion);
        _ = DeclaredTarget(GameFrameTarget.Motion);
        _commandList.ClearRenderTargetView(TemporalRtv(0), NoMotion);
        _commandList.OMSetRenderTargets(TemporalRtv(0), _dsvHeap.GetCPUDescriptorHandleForHeapStart());
        _motionRecorded = true;
    }

    /// <summary>Replaces the scene by its blend with earlier pictures. Runs once, right before the first particles.</summary>
    private void RecordTemporalBlend()
    {
        if (_temporalRecorded || _temporalView is not { } view) return;
        if (_motionRecording) throw new InvalidOperationException("The motion submission was not ended.");
        if (!_motionRecorded) OpenMotion();
        RecordAmbientOcclusion();
        EnterFramePass(GameFramePass.TemporalBlend);
        int older = _newestHistory, newer = 1 - older;
        MoveHistory(older, FrameTargetUse.PixelShaderRead);
        MoveHistory(newer, FrameTargetUse.RenderTarget);
        GraphicsTemporalView earlier = _earlierTemporalView ?? view;
        bool resting = earlier.ViewProjection == view.ViewProjection;
        int blended = Math.Min(_historyFrames, resting ? RestingFrames : MovingFrames);
        Span<float> constants = stackalloc float[TemporalBlendShader.ConstantCount];
        MemoryMarshal.Cast<float, Matrix4x4>(constants[..16])[0] = view.To(earlier);
        constants[16] = WorldWidth; constants[17] = WorldHeight; constants[18] = _worldShift.X; constants[19] = _worldShift.Y;
        constants[20] = 1f / (blended + 1); constants[21] = _historyFrames > 0 ? 1 : 0;
        constants[22] = view.DepthRange.X; constants[23] = view.DepthRange.Y;
        RecordCaptureInput(MemoryMarshal.AsBytes(constants));
        ReadOnlySpan<int> textures = [_sceneDescriptor, _atmosphereDepthDescriptor, _motionDescriptor, _historyDescriptors[older], _occlusionDescriptor];
        DrawFullscreen(_temporalBlend!, TemporalRtv(1 + newer), WorldWidth, WorldHeight, constants, textures[..(_ambientOcclusion.Enabled ? 5 : 4)]);

        EnterFramePass(GameFramePass.CopyTemporalPicture);
        MoveHistory(newer, FrameTargetUse.PixelShaderRead);
        _ = DeclaredTarget(GameFrameTarget.Scene);
        DrawFullscreen(_temporalCopy!, SceneRtv, WorldWidth, WorldHeight, constants, _historyDescriptors[newer]);
        _worldShift = default;
        SetWorldViewport();
        _temporalRecorded = true;
        // Repeated captures of the same moment have to be equal, so they leave no trace.
        if (_captureTarget is not null) return;
        _newestHistory = newer;
        _historyFrames = blended + 1;
        _shiftedFrames++;
        _earlierTemporalView = view;
    }

    private void MoveHistory(int index, FrameTargetUse use)
    {
        _barriers!.Transition(_commandList, _historyTargets[index]!, _historyUses[index], use);
        _historyUses[index] = use;
    }

    private static Vortice.Mathematics.Color4 NoMotion => new(100, 0, 0, 0);

    // The views follow those of the occlusion: motion and the two older pictures.
    private CpuDescriptorHandle TemporalRtv(int target) => new(
        _rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + 3 + target, _rtvDescriptorSize);

    private void CreateTemporalViews()
    {
        if (!TemporalAntialiasing) return;
        _device.CreateRenderTargetView(_motionTarget!, null, TemporalRtv(0));
        _motionDescriptor = CreateTargetView(_motionTarget!, Format.R16G16_Float);
        for (int i = 0; i < 2; i++)
        {
            _historyTargets[i] = _device.CreateCommittedResource(HeapType.Default, ResourceDescription.Texture2D(Format.R16G16B16A16_Float,
                checked((uint)WorldWidthOf(_frame!.Key)), checked((uint)WorldHeightOf(_frame.Key)), mipLevels: 1, flags: ResourceFlags.AllowRenderTarget),
                ResourceStates.RenderTarget);
            _historyTargets[i]!.Name = $"ForgeLine History {i}";
            _historyUses[i] = FrameTargetUse.RenderTarget;
            _device.CreateRenderTargetView(_historyTargets[i], null, TemporalRtv(1 + i));
            _historyDescriptors[i] = CreateTargetView(_historyTargets[i]!, Format.R16G16B16A16_Float);
        }
        ForgetHistory();
    }

    private static int WorldWidthOf(in GameFrameKey key) => GraphicsFramePlan.ScaledDimension(key.Width, key.ResolutionScale);
    private static int WorldHeightOf(in GameFrameKey key) => GraphicsFramePlan.ScaledDimension(key.Height, key.ResolutionScale);

    private void ReleaseTemporalViews()
    {
        if (_motionDescriptor >= 0) _shaderResourceDescriptors.Release(_motionDescriptor);
        _motionDescriptor = -1;
        for (int i = 0; i < 2; i++)
        {
            if (_historyDescriptors[i] >= 0) _shaderResourceDescriptors.Release(_historyDescriptors[i]);
            _historyDescriptors[i] = -1;
            _historyTargets[i]?.Dispose();
            _historyTargets[i] = null;
        }
    }

    private void ReconfigureTemporal()
    {
        _temporalBlend?.Dispose(); _temporalCopy?.Dispose();
        _temporalBlend = _temporalCopy = null;
        if (!TemporalAntialiasing) return;
        _temporalBlend = (D3D12GraphicsPipeline)TemporalBlendShader.CreatePipeline(this);
        _temporalCopy = (D3D12GraphicsPipeline)TemporalBlendShader.CreateCopy(this);
    }
}
