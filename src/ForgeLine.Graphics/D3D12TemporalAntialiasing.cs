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
#pragma warning disable CA1859 // Another filter has to fit here without changing the device.
    private readonly ITemporalFilter _temporalFilter;
#pragma warning restore CA1859
    private int _historyFrames, _shiftedFrames;
    private long _historyResets;
    private ID3D12Resource? _enlargedTarget;
    private int _enlargedDescriptor = -1;
    private bool _enlarged;
    private float _worldScale = 1;
    private bool _motionRecording, _motionRecorded, _temporalRecorded, _submittedTemporal;

    public bool TemporalAntialiasing => _sceneOutput.Enabled && _postProcessing.Temporal;

    /// <summary>The world is smaller than the window, and several of its pictures make one of full size.</summary>
    public bool EnlargesOverTime => TemporalAntialiasing && (_sceneOutput.ResolutionScale < 1 || _sceneOutput.VariableScale);
    public float WorldScale => EnlargesOverTime ? _worldScale : _sceneOutput.ResolutionScale;
    private ID3D12Resource FinishedScene => _enlargedTarget ?? _sceneTarget!;
    private GameFrameTarget SceneTarget => _enlarged ? GameFrameTarget.Enlarged : GameFrameTarget.Scene;
    // A little finer than the size alone asks for, because every frame looks at other places. A variable size keeps the middle of its range.
    private float TextureLevelBias => MathF.Log2(_sceneOutput.VariableScale
        ? MathF.Sqrt(GraphicsSceneOutputSettings.SmallestScale * _sceneOutput.ResolutionScale) : _sceneOutput.ResolutionScale) - .25f;

    public void SetWorldScale(float scale)
    {
        ThrowIfDisposed(); ThrowIfRecording();
        if (!EnlargesOverTime || !_sceneOutput.VariableScale) throw new InvalidOperationException("The size of the world is fixed.");
        if (!float.IsFinite(scale) || scale < GraphicsSceneOutputSettings.SmallestScale || scale > _sceneOutput.ResolutionScale) throw new ArgumentOutOfRangeException(nameof(scale));
        // The targets keep their size, and a smaller world uses only a part of them.
        _worldScale = scale;
    }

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
        _worldShift = GraphicsTemporalView.ShiftOf(_shiftedFrames, GraphicsTemporalView.ShiftsFor(WorldScale));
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
        _commandList.OMSetRenderTargets(SceneRtv, WorldDsv);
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
        if (_temporalRecorded || !TemporalAntialiasing) return;
        bool known = _temporalView.HasValue;
        // Pictures without a camera, such as menus, only get their full size.
        if (!known && !EnlargesOverTime) return;
        GraphicsTemporalView view = _temporalView ?? new(Matrix4x4.Identity, new(0, 1), default, 1, 0);
        if (!known) ForgetHistory();
        if (_motionRecording) throw new InvalidOperationException("The motion submission was not ended.");
        if (!_motionRecorded) OpenMotion();
        RecordAmbientOcclusion();
        EnterFramePass(GameFramePass.TemporalBlend);
        GraphicsTemporalView earlier = _earlierTemporalView ?? view;
        bool resting = earlier.ViewProjection == view.ViewProjection;
        int blended = Math.Min(_historyFrames, FramesFor(resting ? RestingFrames : MovingFrames));
        var input = new TemporalPicture(view, earlier, new(WorldWidth, WorldHeight), new(SceneWidth, SceneHeight), _worldShift, blended, _historyFrames == 0);
        int finished = _temporalFilter.Record(input);

        EnterFramePass(GameFramePass.CopyTemporalPicture);
        Span<float> constants = stackalloc float[TemporalBlendShader.ConstantCount];
        TemporalBlendShader.Write(input, constants);
        if (EnlargesOverTime)
        {
            _ = DeclaredTarget(GameFrameTarget.Enlarged);
            _ = DeclaredTarget(GameFrameTarget.OverlayDepth);
            int depth = DepthDescriptor;
            _enlarged = true;
            DrawFullscreen(_temporalCopy!, SceneRtv, OverlayDsv, SceneWidth, SceneHeight, constants, finished, depth);
        }
        else
        {
            _ = DeclaredTarget(GameFrameTarget.Scene);
            DrawFullscreen(_temporalCopy!, SceneRtv, WorldWidth, WorldHeight, constants, finished);
        }
        _worldShift = default;
        SetWorldViewport();
        _temporalRecorded = true;
        // Repeated captures of the same moment have to be equal, so they leave no trace.
        if (_captureTarget is not null || !known) return;
        _temporalFilter.Keep();
        _historyFrames = blended + 1;
        _shiftedFrames++;
        _earlierTemporalView = view;
    }

    /// <summary>The filter of this engine. It keeps two pictures and writes them in turns.</summary>
    private sealed class OwnTemporalFilter(D3D12GraphicsDevice device) : ITemporalFilter
    {
        private int _newest;

        public int Record(in TemporalPicture picture)
        {
            int older = _newest, newer = 1 - older;
            device.MoveHistory(older, FrameTargetUse.PixelShaderRead);
            device.MoveHistory(newer, FrameTargetUse.RenderTarget);
            Span<float> constants = stackalloc float[TemporalBlendShader.ConstantCount];
            TemporalBlendShader.Write(picture, constants);
            device.RecordCaptureInput(MemoryMarshal.AsBytes(constants));
            ReadOnlySpan<int> textures = [device.SceneDescriptor, device.DepthDescriptor, device._motionDescriptor, device._historyDescriptors[older], device._occlusionDescriptor];
            device.DrawFullscreen(device._temporalBlend!, device.TemporalRtv(1 + newer), (int)picture.Size.X, (int)picture.Size.Y, constants,
                textures[..(device._ambientOcclusion.Enabled ? 5 : 4)]);
            device.MoveHistory(newer, FrameTargetUse.PixelShaderRead);
            return device._historyDescriptors[newer];
        }

        public void Keep() => _newest = 1 - _newest;
    }

    // A smaller world shows fewer places per frame, so more frames are needed for the same quality.
    private int FramesFor(int frames) => Math.Min(96, (int)(frames / (WorldScale * WorldScale)));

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
            _historyTargets[i] = _barriers!.CreateLastingTarget(_device, ResourceDescription.Texture2D(Format.R16G16B16A16_Float,
                checked((uint)SceneWidth), checked((uint)SceneHeight), mipLevels: 1, flags: ResourceFlags.AllowRenderTarget),
                FrameTargetUse.RenderTarget);
            _historyTargets[i]!.Name = $"ForgeLine History {i}";
            _historyUses[i] = FrameTargetUse.RenderTarget;
            _device.CreateRenderTargetView(_historyTargets[i], null, TemporalRtv(1 + i));
            _historyDescriptors[i] = CreateTargetView(_historyTargets[i]!, Format.R16G16B16A16_Float);
        }
        if (_enlargedTarget is not null)
        {
            _device.CreateRenderTargetView(_enlargedTarget, null, new(_rtvHeap.GetCPUDescriptorHandleForHeapStart(), _configuration.BufferCount + 8, _rtvDescriptorSize));
            _enlargedDescriptor = CreateTargetView(_enlargedTarget, Format.R16G16B16A16_Float);
        }
        ForgetHistory();
    }

    private void ReleaseTemporalViews()
    {
        ReleaseTargetView(ref _motionDescriptor);
        ReleaseTargetView(ref _enlargedDescriptor);
        _enlarged = false;
        for (int i = 0; i < 2; i++)
        {
            ReleaseTargetView(ref _historyDescriptors[i]);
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
