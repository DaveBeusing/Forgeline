using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private struct FrameTargetSlot
    {
        internal ID3D12Resource? Resource;
        internal FrameTargetUse Use;
        // False while another target owns the shared memory.
        internal bool Active;
        internal bool Shared;
    }

    private D3D12FrameBarriers? _barriers;
    private GameFrame? _frame;
    private FrameTargetMemory? _frameMemory;
    private ID3D12Heap? _frameHeap;
    private FrameTargetSlot[] _frameSlots = [];
    private int _framePosition = -1;
    private bool _frameEventOpen;
    // Clearing is fast only with the color for which the scene target was created.
    private GraphicsColor _sceneBackground = GraphicsColor.ForgeLineClear;

    internal bool UsesEnhancedBarriers => _barriers!.Enhanced;
    internal GameFrame Frame => _frame!;
    internal FrameTargetMemory FrameMemory => _frameMemory!;

    private GameFrameKey CurrentFrameKey(int width, int height) => new(width, height, _configuration.BufferCount, _sceneOutput.Enabled,
        _sceneOutput.Enabled ? _sceneOutput.ResolutionScale : 1, _atmosphere.Enabled, _particleDepth, _directionalShadows.Resolution,
        _postFrameCoverageMode is not null || !_configuration.ShareTargetMemory, Math.Max(1, _directionalShadows.CascadeCount), _ambientOcclusion.Enabled, TemporalAntialiasing);

    /// <summary>Creates all targets that live on the card between passes. The swap chain brings the picture itself.</summary>
    private void CreateFrameTargets(int width, int height)
    {
        GameFrameKey key = CurrentFrameKey(width, height);
        if (_frame is null || _frame.Key != key) _frame = new(key);
        FrameGraph graph = _frame.Graph;
        _barriers ??= new(_device, _configuration.AllowEnhancedBarriers);
        int count = graph.Targets.Count;
        var descriptions = new ResourceDescription[count];
        var requests = new FrameTargetMemory.Request[count];
        for (int i = 0; i < count; i++)
        {
            if (graph.Targets[i].External) continue;
            descriptions[i] = DescribeFrameTarget(graph.Targets[i], i);
            var needed = _device.GetResourceAllocationInfo(descriptions[i]);
            requests[i] = new(checked((long)needed.SizeInBytes), checked((long)needed.Alignment));
        }
        _frameMemory = FrameTargetMemory.Place(graph, requests);
        _frameSlots = new FrameTargetSlot[count];
        _frameHeap = _device.CreateHeap<ID3D12Heap>(new HeapDescription(checked((ulong)_frameMemory.TotalBytes), HeapType.Default,
            flags: HeapFlags.AllowOnlyRenderTargetDepthStencilTextures));
        _frameHeap.Name = "ForgeLine Frame Targets";
        for (int i = 0; i < count; i++)
        {
            if (graph.Targets[i].External) continue;
            FrameTargetUse use = FirstUse(graph, i);
            ref FrameTargetSlot slot = ref _frameSlots[i];
            slot.Resource = _barriers.CreateTarget(_device, _frameHeap, checked((ulong)_frameMemory.OffsetOf(i)), descriptions[i], use,
                use == FrameTargetUse.DepthWrite ? new ClearValue(DepthBufferFormat, i == _frame.IndexOf(GameFrameTarget.Shadows) ? 1 : GraphicsDepth.Background, 0)
                    : new ClearValue(descriptions[i].Format, i == _frame.IndexOf(GameFrameTarget.Scene) ? RenderTargetClearColor(_sceneBackground, true) :
                        i == _frame.IndexOf(GameFrameTarget.Motion) ? NoMotion : OcclusionClear));
            slot.Resource.Name = $"ForgeLine {graph.Targets[i].Name}";
            slot.Use = use;
            for (int other = 0; other < count; other++) slot.Shared |= _frameMemory.Overlap(i, other);
            slot.Active = !slot.Shared;
        }
        _depthTarget = NativeTarget(GameFrameTarget.Depth);
        _sceneTarget = NativeTarget(GameFrameTarget.Scene);
        if (_sceneTarget is not null) _sceneBackgroundPipeline ??= CreateSceneBackground();
        _overlayDepthTarget = NativeTarget(GameFrameTarget.OverlayDepth);
        _shadowTarget = NativeTarget(GameFrameTarget.Shadows);
        _occlusionSearchTarget = NativeTarget(GameFrameTarget.OcclusionSearch);
        _occlusionTarget = NativeTarget(GameFrameTarget.Occlusion);
        _motionTarget = NativeTarget(GameFrameTarget.Motion);
        Console.WriteLine($"[graphics:targets] size={width}x{height} bytes={_frameMemory.TotalBytes} " +
            $"withoutSharing={_frameMemory.SeparateBytes} passes={graph.Order.Count} enhancedBarriers={_barriers.Enhanced}");

        ID3D12Resource? NativeTarget(GameFrameTarget target) =>
            _frame.IndexOf(target) is >= 0 and int index ? _frameSlots[index].Resource : null;
    }

    /// <summary>
    /// Creates the scene target again when a scene brings another background of its own. A match keeps one background,
    /// so this happens once. Other colors are cleared as they are.
    /// </summary>
    private void PrepareSceneBackground(GraphicsColor color)
    {
        if (!_sceneOutput.Enabled || !color.IsSceneLight || color == _sceneBackground || _surfaceLifecycle.IsSuspended) return;
        WaitForIdle();
        ReleaseRenderTargets();
        _sceneBackground = color;
        ResetFrameMeasurements();
        CreateRenderTargets(_surfaceLifecycle.Width, _surfaceLifecycle.Height);
    }

    private ResourceDescription DescribeFrameTarget(FrameGraphTarget target, int index)
    {
        GraphicsFrameTargetDescriptor size = target.Description;
        bool color = size.Format != GraphicsFrameTargetFormat.Depth32Float;
        bool readable = index != _frame!.IndexOf(GameFrameTarget.OverlayDepth) &&
            (index != _frame.IndexOf(GameFrameTarget.Depth) || _atmosphere.Enabled || _particleDepth || _ambientOcclusion.Enabled || TemporalAntialiasing || ScaledScene);
        // Snapshots of finished frames describe the depth targets with all their mip levels. Nothing else needs them.
        bool allMips = _postFrameCoverageMode is not null && !color && index != _frame.IndexOf(GameFrameTarget.Shadows);
        return ResourceDescription.Texture2D(color ? NativeFormat(size.Format) : readable ? Format.R32_Typeless : DepthBufferFormat,
            checked((uint)size.Width), checked((uint)size.Height), mipLevels: (ushort)(allMips ? 0 : 1),
            flags: color ? ResourceFlags.AllowRenderTarget : ResourceFlags.AllowDepthStencil);
    }

    private static FrameTargetUse FirstUse(FrameGraph graph, int target)
    {
        foreach (var use in graph.UsesOf(graph.Order[graph.LifetimeOf(target).First].Index))
            if (use.Target == target) return use.Use;
        throw new InvalidOperationException("The first pass of a target does not use it.");
    }

    private void ReleaseFrameTargets()
    {
        foreach (ref FrameTargetSlot slot in _frameSlots.AsSpan())
            if (slot.Resource is { } resource && Array.IndexOf(_renderTargets, resource) < 0) resource.Dispose();
        _frameSlots = [];
        _depthTarget = _sceneTarget = _overlayDepthTarget = _shadowTarget = _occlusionSearchTarget = _occlusionTarget = _motionTarget = null;
        _frameHeap?.Dispose();
        _frameHeap = null;
        _frameMemory = null;
    }

    private void BeginFramePasses(ID3D12Resource picture)
    {
        _framePosition = -1;
        _frameEventOpen = false;
        ref FrameTargetSlot slot = ref _frameSlots[_frame!.IndexOf(GameFrameTarget.Picture)];
        slot.Resource = picture;
        slot.Use = FrameTargetUse.Present;
        slot.Active = true;
    }

    /// <summary>
    /// Starts the next pass: its barriers, its timestamp and its name in graphics debuggers. Passes in between may be
    /// left out, going back is an error.
    /// </summary>
    private void EnterFramePass(GameFramePass pass)
    {
        FrameGraph graph = _frame!.Graph;
        int index = _frame.IndexOf(pass), position = index < 0 ? -1 : graph.PositionOf(index);
        if (position < 0) throw new InvalidOperationException($"The frame has no pass '{pass}' with the current settings.");
        if (position <= _framePosition)
            throw new InvalidOperationException($"Pass '{pass}' cannot follow '{graph.Order[_framePosition].Name}'.");
        _framePosition = position;
        FrameGraphPassDeclaration declaration = graph.Order[position];
        CloseFrameEvent();
        MarkTiming(declaration.Timing);
        OpenFrameEvent(declaration.Name);
        foreach (FrameGraph.TargetUse use in graph.UsesOf(index)) PrepareTarget(use);
    }

    private void PrepareTarget(FrameGraph.TargetUse use)
    {
        ref FrameTargetSlot slot = ref _frameSlots[use.Target];
        if (!slot.Active)
        {
            // Nothing wrote this target in this frame, so there is nothing to read either.
            if (!use.Fresh) return;
            bool wait = false;
            for (int i = 0; i < _frameSlots.Length; i++)
            {
                ref FrameTargetSlot other = ref _frameSlots[i];
                if (!other.Active || !_frameMemory!.Overlap(use.Target, i)) continue;
                _barriers!.LeaveMemory(_commandList, other.Resource!, other.Use, use.Use);
                other.Active = false;
                wait = true;
            }
            _barriers!.TakeMemory(_commandList, slot.Resource!, slot.Use, use.Use, wait);
            slot.Active = true;
        }
        else _barriers!.Transition(_commandList, slot.Resource!, slot.Use, use.Use);
        slot.Use = use.Use;
    }

    /// <summary>Returns the target for the running pass and refuses it if the pass did not declare it.</summary>
    private ID3D12Resource DeclaredTarget(GameFrameTarget target)
    {
        int index = _frame!.IndexOf(target);
        FrameGraphPassDeclaration pass = _frame.Graph.Order[_framePosition];
        if (index < 0 || !_frame.Graph.Declares(pass.Index, index))
            throw new InvalidOperationException($"Pass '{pass.Name}' uses '{target}' without declaring it.");
        return _frameSlots[index].Resource!;
    }

    private void OpenFrameEvent(string name)
    {
        _commandList.BeginEvent(name);
        _frameEventOpen = true;
    }

    private void CloseFrameEvent()
    {
        if (!_frameEventOpen) return;
        _commandList.EndEvent();
        _frameEventOpen = false;
    }
}
