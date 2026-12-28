using Vortice.Direct3D12;
using Feature = Vortice.Direct3D12.Feature;

namespace ForgeLine.Graphics;

/// <summary>
/// The only place that writes barriers for frame targets. Uses enhanced barriers where the driver has them. A target
/// must never see both kinds, so everything that touches frame targets has to come through here.
/// </summary>
internal sealed class D3D12FrameBarriers : IDisposable
{
    private const uint AllSubresources = uint.MaxValue;
    private readonly TextureBarrier[] _single = new TextureBarrier[1];
    private readonly GlobalBarrier[] _global = new GlobalBarrier[1];
    private readonly ID3D12Device10? _device;
    private ID3D12GraphicsCommandList? _commands;
    private ID3D12GraphicsCommandList7? _enhancedCommands;

    internal D3D12FrameBarriers(ID3D12Device device, bool allowEnhanced)
    {
        var options = new FeatureDataD3D12Options12();
        if (allowEnhanced && device.CheckFeatureSupport(Feature.Options12, ref options) && options.EnhancedBarriersSupported)
            _device = device.QueryInterfaceOrNull<ID3D12Device10>();
    }

    internal bool Enhanced => _device is not null;

    internal ID3D12Resource CreateTarget(ID3D12Device device, ID3D12Heap heap, ulong offset, in ResourceDescription description,
        FrameTargetUse use, ClearValue clear)
    {
        if (_device is null) return device.CreatePlacedResource<ID3D12Resource>(heap, offset, description, StateOf(use), clear);
        return _device.CreatePlacedResource2<ID3D12Resource>(heap, offset, Extend(description), LayoutOf(use), clear, []);
    }

    /// <summary>A target with its own memory, for content that outlives the frame.</summary>
    internal ID3D12Resource CreateLastingTarget(ID3D12Device device, in ResourceDescription description, FrameTargetUse use, ClearValue? clear = null) => _device is null
        ? device.CreateCommittedResource(HeapType.Default, description, StateOf(use), clear)
        : _device.CreateCommittedResource3<ID3D12Resource>(HeapProperties.DefaultHeapProperties, HeapFlags.None, Extend(description), LayoutOf(use), clear, null, []);

    private static ResourceDescription1 Extend(in ResourceDescription description) => new(description.Dimension, description.Alignment,
        description.Width, description.Height, description.DepthOrArraySize, description.MipLevels, description.Format,
        description.SampleDescription.Count, description.SampleDescription.Quality, description.Layout, description.Flags, 0, 0, 0);

    internal void Transition(ID3D12GraphicsCommandList commands, ID3D12Resource resource, FrameTargetUse from, FrameTargetUse to)
    {
        if (from == to && from != FrameTargetUse.UnorderedAccess) return;
        if (_device is null)
        {
            if (from == to) commands.ResourceBarrierUnorderedAccessView(resource);
            else commands.ResourceBarrierTransition(resource, StateOf(from), StateOf(to));
            return;
        }
        Write(commands, Describe(resource, from, to));
    }

    /// <summary>Ends the use of shared memory. <see cref="TakeMemory"/> has to follow for the next owner.</summary>
    internal void LeaveMemory(ID3D12GraphicsCommandList commands, ID3D12Resource resource, FrameTargetUse use, FrameTargetUse nextUse)
    {
        // The older kind names both sides in one barrier, which TakeMemory writes.
        if (_device is null) return;
        TextureBarrier leave = Describe(resource, use, nextUse);
        leave.AccessAfter = BarrierAccess.NoAccess;
        leave.LayoutAfter = BarrierLayout.Undefined;
        Write(commands, leave);
        // The barrier above only speaks about the old target, and some drivers do not let work on the new one wait for it.
        // Without this, the next owner could overwrite a shadow map that the last objects still read.
        // It names no kind of access, because a pair such as depth and color is not allowed here and ends the command list.
        _global[0] = new GlobalBarrier(leave.SyncBefore, leave.SyncAfter, BarrierAccess.Common, BarrierAccess.Common);
        _enhancedCommands!.Barrier(new BarrierGroup(_global));
    }

    /// <summary>Hands shared memory to a target. Its new content has to be cleared or written completely.</summary>
    internal void TakeMemory(ID3D12GraphicsCommandList commands, ID3D12Resource resource, FrameTargetUse before, FrameTargetUse use)
    {
        if (_device is null)
        {
            commands.ResourceBarrierAliasing(null!, resource);
            if (before != use) commands.ResourceBarrierTransition(resource, StateOf(before), StateOf(use));
            return;
        }
        // An inactive target may already have been used or released earlier in this ExecuteCommandLists scope.
        // No overlapping active owner does not imply first use: NONE would forbid those earlier accesses/barriers.
        TextureBarrier take = Describe(resource, before, use);
        take.AccessBefore = BarrierAccess.NoAccess;
        take.LayoutBefore = BarrierLayout.Undefined;
        take.Flags = TextureBarrierFlags.Discard;
        Write(commands, take);
    }

    internal static ResourceStates StateOf(FrameTargetUse use) => use switch
    {
        FrameTargetUse.RenderTarget => ResourceStates.RenderTarget,
        FrameTargetUse.DepthWrite => ResourceStates.DepthWrite,
        FrameTargetUse.UnorderedAccess => ResourceStates.UnorderedAccess,
        FrameTargetUse.PixelShaderRead => ResourceStates.PixelShaderResource,
        FrameTargetUse.ShaderRead => ResourceStates.AllShaderResource,
        FrameTargetUse.CopySource => ResourceStates.CopySource,
        FrameTargetUse.CopyTarget => ResourceStates.CopyDest,
        FrameTargetUse.Present => ResourceStates.Present,
        _ => throw new ArgumentOutOfRangeException(nameof(use))
    };

    private static BarrierLayout LayoutOf(FrameTargetUse use) => use switch
    {
        FrameTargetUse.RenderTarget => BarrierLayout.RenderTarget,
        FrameTargetUse.DepthWrite => BarrierLayout.DepthStencilWrite,
        FrameTargetUse.UnorderedAccess => BarrierLayout.UnorderedAccess,
        FrameTargetUse.PixelShaderRead or FrameTargetUse.ShaderRead => BarrierLayout.ShaderResource,
        FrameTargetUse.CopySource => BarrierLayout.CopySource,
        FrameTargetUse.CopyTarget => BarrierLayout.CopyDestination,
        FrameTargetUse.Present => BarrierLayout.Present,
        _ => throw new ArgumentOutOfRangeException(nameof(use))
    };

    private static (BarrierSync Sync, BarrierAccess Access) ScopeOf(FrameTargetUse use) => use switch
    {
        FrameTargetUse.RenderTarget => (BarrierSync.RenderTarget, BarrierAccess.RenderTarget),
        FrameTargetUse.DepthWrite => (BarrierSync.DepthStencil, BarrierAccess.DepthStencilWrite),
        FrameTargetUse.UnorderedAccess => (BarrierSync.AllShading, BarrierAccess.UnorderedAccess),
        FrameTargetUse.PixelShaderRead => (BarrierSync.PixelShading, BarrierAccess.ShaderResource),
        FrameTargetUse.ShaderRead => (BarrierSync.AllShading, BarrierAccess.ShaderResource),
        FrameTargetUse.CopySource => (BarrierSync.Copy, BarrierAccess.CopySource),
        FrameTargetUse.CopyTarget => (BarrierSync.Copy, BarrierAccess.CopyDestination),
        // Presenting is not work of a command list, so nothing has to wait for it.
        FrameTargetUse.Present => (BarrierSync.None, BarrierAccess.NoAccess),
        _ => throw new ArgumentOutOfRangeException(nameof(use))
    };

    private static TextureBarrier Describe(ID3D12Resource resource, FrameTargetUse from, FrameTargetUse to)
    {
        var (syncBefore, accessBefore) = ScopeOf(from);
        var (syncAfter, accessAfter) = ScopeOf(to);
        return new TextureBarrier
        {
            SyncBefore = syncBefore, SyncAfter = syncAfter, AccessBefore = accessBefore, AccessAfter = accessAfter,
            LayoutBefore = LayoutOf(from), LayoutAfter = LayoutOf(to), Resource = resource,
            Subresources = new BarrierSubresourceRange { IndexOrFirstMipLevel = AllSubresources }
        };
    }

    private void Write(ID3D12GraphicsCommandList commands, TextureBarrier barrier)
    {
        if (!ReferenceEquals(commands, _commands))
        {
            _enhancedCommands?.Dispose();
            _enhancedCommands = commands.QueryInterface<ID3D12GraphicsCommandList7>();
            _commands = commands;
        }
        _single[0] = barrier;
        _enhancedCommands!.Barrier(new BarrierGroup(_single));
    }

    public void Dispose()
    {
        _enhancedCommands?.Dispose();
        _device?.Dispose();
        _enhancedCommands = null;
        _commands = null;
    }
}
