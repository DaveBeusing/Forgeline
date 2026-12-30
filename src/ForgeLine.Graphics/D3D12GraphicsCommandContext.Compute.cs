using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsCommandContext
{
    private const int VertexSlots = 32, ShaderBufferSlot = VertexSlots + 1;
    private const int MaximumGroups = 65535;
    private D3D12ComputePipeline? _computePipeline;
    // Written by the graphics card and bound as vertices or, in the last two entries, as indices and for the vertex shader.
    private D3D12GraphicsBuffer?[]? _writableInputs;

    public bool MayUseEarlierFrames => _owner.MayUseEarlierFrames;

    public void SetComputePipeline(IGraphicsComputePipeline pipeline)
    {
        ValidateRecording();
        ArgumentNullException.ThrowIfNull(pipeline);
        if (pipeline is not D3D12ComputePipeline native || !ReferenceEquals(native.Owner, _owner))
            throw new ArgumentException("The compute pipeline was not created by this graphics device.", nameof(pipeline));
        _owner.RejectFrameEvidence();
        _owner.UseResource(native.Lifetime);
        InvalidatePipelineBindings();
        _owner.ComputeBindings.Clear();
        _computePipeline = native;
        _commandList.SetComputeRootSignature(native.RootSignature);
        _commandList.SetPipelineState(native.PipelineState);
        BindHeap();
    }

    public void SetComputeConstants(ReadOnlySpan<uint> values)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        if (values.Length != pipeline.Description.ConstantCount || values.IsEmpty)
            throw new ArgumentException($"The compute pipeline expects {pipeline.Description.ConstantCount} constants.", nameof(values));
        _owner.RecordCaptureInput(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values));
        _commandList.SetComputeRoot32BitConstants(0, values);
        _owner.ComputeBindings.Constants = true;
    }

    public void SetComputeBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.BufferCount);
        D3D12GraphicsBuffer native = ValidateBuffer(buffer);
        if (native.Description.Memory == GraphicsBufferMemory.Readback)
            throw new ArgumentException("A shader cannot read a readback buffer.", nameof(buffer));
        _ = CheckRange(native, offsetInBytes, 4);
        _owner.ComputeBindings.Buffers[slot] = native;
        _owner.ComputeBindings.BufferAddresses[slot] = native.Resource.GPUVirtualAddress + (ulong)offsetInBytes;
    }

    public void SetComputeWritableBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.WritableBufferCount);
        D3D12GraphicsBuffer native = RequireWritable(buffer);
        _ = CheckRange(native, offsetInBytes, 4);
        _owner.ComputeBindings.WritableBuffers[slot] = native;
        _owner.ComputeBindings.WritableBufferAddresses[slot] = native.Resource.GPUVirtualAddress + (ulong)offsetInBytes;
    }

    public void SetComputeTexture(int slot, IGraphicsTexture texture)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.TextureCount);
        ArgumentNullException.ThrowIfNull(texture);
        if (texture is not D3D12GraphicsTexture native || !ReferenceEquals(native.Owner, _owner))
            throw new ArgumentException("The graphics texture was not created by this graphics device.", nameof(texture));
        _owner.UseResource(native.Lifetime);
        _owner.ComputeBindings.Textures[slot] = native;
        _owner.ComputeBindings.TextureViews[slot] = native.GpuDescriptorHandle;
    }

    public void SetComputeTexture(int slot, IGraphicsWritableTexture texture, int? mip = null)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.TextureCount);
        D3D12WritableTexture native = ValidateTexture(texture, mip ?? 0);
        _owner.ComputeBindings.Textures[slot] = native;
        _owner.ComputeBindings.TextureViews[slot] = _owner.ShaderViewHandle(native.ReadDescriptor(mip));
        _owner.ComputeBindings.TextureMips[slot] = mip;
    }

    public void SetComputeWritableTexture(int slot, IGraphicsWritableTexture texture, int mip = 0)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.WritableTextureCount);
        D3D12WritableTexture native = ValidateTexture(texture, mip);
        _owner.ComputeBindings.WritableTextures[slot] = native;
        _owner.ComputeBindings.WritableTextureMips[slot] = mip;
    }

    public void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1)
    {
        CheckGroups(groupsX, nameof(groupsX));
        CheckGroups(groupsY, nameof(groupsY));
        CheckGroups(groupsZ, nameof(groupsZ));
        PrepareDispatch();
        if (groupsX == 0 || groupsY == 0 || groupsZ == 0) return;
        _commandList.Dispatch((uint)groupsX, (uint)groupsY, (uint)groupsZ);
    }

    public void DispatchIndirect(IGraphicsBuffer arguments, int offsetInBytes = 0)
    {
        RequireComputePipeline();
        D3D12GraphicsBuffer native = ValidateArguments(arguments, offsetInBytes, GraphicsDispatchArguments.SizeInBytes);
        if (Array.IndexOf(_owner.ComputeBindings.WritableBuffers, native) >= 0)
            throw new InvalidOperationException("A dispatch cannot write the buffer that holds its own size.");
        PrepareDispatch();
        native.UseForReading(_commandList);
        _commandList.ExecuteIndirect(_owner.DispatchSignature, 1, native.Resource, (ulong)offsetInBytes, null, 0);
    }

    public void DrawIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0,
        IGraphicsBuffer? count = null, int countOffsetInBytes = 0) =>
        DrawIndirect(_owner.DrawSignature, GraphicsDrawArguments.SizeInBytes, arguments, maximumDraws, offsetInBytes, count, countOffsetInBytes);

    public void DrawIndexedIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0,
        IGraphicsBuffer? count = null, int countOffsetInBytes = 0) =>
        DrawIndirect(_owner.DrawIndexedSignature, GraphicsDrawIndexedArguments.SizeInBytes, arguments, maximumDraws, offsetInBytes, count, countOffsetInBytes);

    private void DrawIndirect(ID3D12CommandSignature signature, int stride, IGraphicsBuffer arguments, int maximumDraws, int offsetInBytes,
        IGraphicsBuffer? count, int countOffsetInBytes)
    {
        ValidateRecording();
        if (_pipeline is null) throw new InvalidOperationException("A graphics pipeline must be bound before drawing.");
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDraws, 1);
        D3D12GraphicsBuffer native = ValidateArguments(arguments, offsetInBytes, checked((long)maximumDraws * stride));
        D3D12GraphicsBuffer? nativeCount = count is null ? null : ValidateArguments(count, countOffsetInBytes, 4);
        _owner.RejectFrameEvidence();
        _owner.RecordIndirectDraws();
        PrepareWritableInputs();
        native.UseForReading(_commandList);
        nativeCount?.UseForReading(_commandList);
        _commandList.ExecuteIndirect(signature, (uint)maximumDraws, native.Resource, (ulong)offsetInBytes, nativeCount?.Resource, (ulong)countOffsetInBytes);
    }

    public bool CanReadSceneDepth => _owner.CanReadSceneDepth;
    public (int Width, int Height) SceneDepthSize => _owner.SceneDepthSize;
    public (int Width, int Height) LargestSceneDepthSize => _owner.LargestSceneDepthSize;

    public void BeginSceneDepthReading()
    {
        ValidateRecording();
        _owner.RejectFrameEvidence();
        _owner.BeginSceneDepthReading();
    }

    public void EndSceneDepthReading()
    {
        ValidateRecording();
        _owner.EndSceneDepthReading();
    }

    public void SetComputeSceneDepth(int slot)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.TextureCount);
        _owner.ComputeBindings.Textures[slot] = _owner.SceneDepthForReading;
        _owner.ComputeBindings.TextureViews[slot] = _owner.ShaderViewHandle(_owner.SceneDepthDescriptor);
        _owner.ComputeBindings.TextureMips[slot] = null;
    }

    /// <summary>Reads a target of the frame. The running pass has to declare it.</summary>
    internal void SetComputeTarget(int slot, ID3D12Resource target, int descriptor)
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        CheckSlot(slot, pipeline.Description.TextureCount);
        _owner.ComputeBindings.Textures[slot] = target;
        _owner.ComputeBindings.TextureViews[slot] = _owner.ShaderViewHandle(descriptor);
        _owner.ComputeBindings.TextureMips[slot] = null;
    }

    public void ClearBuffer(IGraphicsBuffer buffer, uint value = 0)
    {
        D3D12GraphicsBuffer native = RequireWritable(buffer);
        _owner.RejectFrameEvidence();
        BindHeap();
        native.UseForWriting(_commandList);
        int view = native.ClearView;
        _commandList.ClearUnorderedAccessViewUint(_owner.ShaderViewHandle(view), _owner.ClearView(view), native.Resource,
            new Vortice.Mathematics.Int4(unchecked((int)value)));
    }

    public void CopyBuffer(IGraphicsBuffer source, IGraphicsBuffer target, int sizeInBytes, int sourceOffsetInBytes = 0, int targetOffsetInBytes = 0)
    {
        D3D12GraphicsBuffer from = ValidateBuffer(source);
        D3D12GraphicsBuffer to = ValidateCopyTarget(target);
        ArgumentOutOfRangeException.ThrowIfLessThan(sizeInBytes, 1);
        if (from.Description.Memory == GraphicsBufferMemory.Readback) throw new ArgumentException("A readback buffer cannot be copied.", nameof(source));
        if (ReferenceEquals(from, to)) throw new ArgumentException("A buffer cannot be copied onto itself.", nameof(target));
        if ((ulong)sizeInBytes > CheckRange(from, sourceOffsetInBytes, 1)) throw new ArgumentOutOfRangeException(nameof(sizeInBytes));
        if ((ulong)sizeInBytes > CheckRange(to, targetOffsetInBytes, 1)) throw new ArgumentOutOfRangeException(nameof(sizeInBytes));
        _owner.RejectFrameEvidence();
        from.UseForReading(_commandList);
        to.UseForCopy(_commandList);
        _commandList.CopyBufferRegion(to.Resource, (ulong)targetOffsetInBytes, from.Resource, (ulong)sourceOffsetInBytes, (ulong)sizeInBytes);
    }

    public void CopyTexture(IGraphicsWritableTexture source, int mip, IGraphicsBuffer target, int targetOffsetInBytes = 0)
    {
        ValidateRecording();
        D3D12WritableTexture from = ValidateTexture(source, mip);
        D3D12GraphicsBuffer to = ValidateCopyTarget(target);
        if ((ulong)from.Description.CopyBytes(mip) > CheckRange(to, targetOffsetInBytes, 512))
            throw new ArgumentException("The target buffer is too small for this mip.", nameof(target));
        _owner.RejectFrameEvidence();
        from.Use(_commandList, mip, ResourceStates.CopySource);
        to.UseForCopy(_commandList);
        ResourceDescription description = from.Resource.Description;
        var footprint = new PlacedSubresourceFootPrint
        {
            Offset = (ulong)targetOffsetInBytes,
            Footprint = new(description.Format, (uint)from.Description.MipWidth(mip), (uint)from.Description.MipHeight(mip), 1,
                (uint)from.Description.CopyRowPitch(mip))
        };
        _commandList.CopyTextureRegion(new TextureCopyLocation(to.Resource, footprint), 0, 0, 0, new TextureCopyLocation(from.Resource, (uint)mip));
    }

    public void SetPixelTexture(int slot, IGraphicsWritableTexture texture)
    {
        ValidateRecording();
        if (_pipeline is null) throw new InvalidOperationException("A graphics pipeline must be bound before setting pixel textures.");
        CheckSlot(slot, _pipeline.Description.PixelTextureCount);
        D3D12WritableTexture native = ValidateTexture(texture, 0);
        _owner.RejectFrameEvidence();
        native.Use(_commandList, null, ResourceStates.AllShaderResource);
        BindHeap();
        _commandList.SetGraphicsRootDescriptorTable((uint)((_pipeline.Description.VertexRootConstantCount > 0 ? 1 : 0) + slot),
            _owner.ShaderViewHandle(native.ReadDescriptor(null)));
        _owner.InvalidateTextureBindings();
    }

    private void PrepareDispatch()
    {
        D3D12ComputePipeline pipeline = RequireComputePipeline();
        GraphicsComputePipelineDescription description = pipeline.Description;
        D3D12ComputeBindings bound = _owner.ComputeBindings;
        if (description.ConstantCount > 0 && !bound.Constants) throw new InvalidOperationException("The compute constants were not set.");
        RequireBound(bound.Buffers, description.BufferCount, "buffer");
        RequireBound(bound.WritableBuffers, description.WritableBufferCount, "writable buffer");
        RequireBound(bound.Textures, description.TextureCount, "texture");
        RequireBound(bound.WritableTextures, description.WritableTextureCount, "writable texture");
        for (int slot = 0; slot < description.WritableBufferCount; slot++)
            if (Array.IndexOf(bound.Buffers, bound.WritableBuffers[slot]) >= 0)
                throw new InvalidOperationException("A dispatch cannot read and write the same buffer.");
        for (int slot = 0; slot < description.WritableTextureCount; slot++)
            for (int read = 0; read < description.TextureCount; read++)
                if (ReferenceEquals(bound.Textures[read], bound.WritableTextures[slot]) &&
                    (bound.TextureMips[read] is not { } mip || mip == bound.WritableTextureMips[slot]))
                    throw new InvalidOperationException("A dispatch cannot read and write the same mip.");

        for (int slot = 0; slot < description.BufferCount; slot++) bound.Buffers[slot]!.UseForReading(_commandList);
        for (int slot = 0; slot < description.TextureCount; slot++)
            (bound.Textures[slot] as D3D12WritableTexture)?.Use(_commandList, bound.TextureMips[slot], ResourceStates.AllShaderResource);
        for (int slot = 0; slot < description.WritableBufferCount; slot++) bound.WritableBuffers[slot]!.UseForWriting(_commandList);
        for (int slot = 0; slot < description.WritableTextureCount; slot++)
            bound.WritableTextures[slot]!.Use(_commandList, bound.WritableTextureMips[slot], ResourceStates.UnorderedAccess);

        // An input has to be readable from the moment it is bound, so binding comes after the barriers, for every dispatch.
        for (int slot = 0; slot < description.BufferCount; slot++)
            _commandList.SetComputeRootShaderResourceView(pipeline.BufferParameter(slot), bound.BufferAddresses[slot]);
        for (int slot = 0; slot < description.WritableBufferCount; slot++)
            _commandList.SetComputeRootUnorderedAccessView(pipeline.WritableBufferParameter(slot), bound.WritableBufferAddresses[slot]);
        for (int slot = 0; slot < description.TextureCount; slot++)
            _commandList.SetComputeRootDescriptorTable(pipeline.TextureParameter(slot), bound.TextureViews[slot]);
        for (int slot = 0; slot < description.WritableTextureCount; slot++)
            _commandList.SetComputeRootDescriptorTable(pipeline.WritableTextureParameter(slot),
                _owner.ShaderViewHandle(bound.WritableTextures[slot]!.WriteDescriptor(bound.WritableTextureMips[slot])));
    }

    private static void RequireBound(object?[] bound, int count, string kind)
    {
        for (int slot = 0; slot < count; slot++)
            if (bound[slot] is null) throw new InvalidOperationException($"The compute pipeline has no {kind} in slot {slot}.");
    }

    // A dispatch after the binding may have written the buffer again.
    private void PrepareWritableInputs()
    {
        if (_writableInputs is null) return;
        foreach (D3D12GraphicsBuffer? input in _writableInputs) input?.UseForReading(_commandList);
    }

    private void RememberInput(int slot, D3D12GraphicsBuffer buffer)
    {
        if (buffer.Description.Writable) (_writableInputs ??= new D3D12GraphicsBuffer?[VertexSlots + 2])[slot] = buffer;
        else if (_writableInputs is not null && slot < _writableInputs.Length) _writableInputs[slot] = null;
    }

    private D3D12ComputePipeline RequireComputePipeline()
    {
        ValidateRecording();
        return _computePipeline ?? throw new InvalidOperationException("A compute pipeline must be set first.");
    }

    private D3D12GraphicsBuffer RequireWritable(IGraphicsBuffer buffer)
    {
        D3D12GraphicsBuffer native = ValidateBuffer(buffer);
        return native.Description.Writable ? native : throw new ArgumentException("The buffer was not created as writable.", nameof(buffer));
    }

    private D3D12GraphicsBuffer ValidateCopyTarget(IGraphicsBuffer buffer)
    {
        D3D12GraphicsBuffer native = ValidateBuffer(buffer);
        return native.Description.Writable || native.Description.Memory == GraphicsBufferMemory.Readback ? native
            : throw new ArgumentException("Only writable and readback buffers can be the target of a copy.", nameof(buffer));
    }

    private D3D12GraphicsBuffer ValidateArguments(IGraphicsBuffer buffer, int offsetInBytes, long sizeInBytes)
    {
        D3D12GraphicsBuffer native = ValidateBuffer(buffer);
        if (native.Description.Memory == GraphicsBufferMemory.Readback)
            throw new ArgumentException("A readback buffer cannot hold arguments.", nameof(buffer));
        if ((ulong)sizeInBytes > CheckRange(native, offsetInBytes, 4))
            throw new ArgumentException("The arguments reach beyond the end of the buffer.", nameof(buffer));
        return native;
    }

    private D3D12WritableTexture ValidateTexture(IGraphicsWritableTexture texture, int mip)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (texture is not D3D12WritableTexture native || !ReferenceEquals(native.Owner, _owner))
            throw new ArgumentException("The texture was not created by this graphics device.", nameof(texture));
        CheckSlot(mip, native.Description.MipCount);
        _owner.UseResource(native.Lifetime);
        return native;
    }

    private static ulong CheckRange(D3D12GraphicsBuffer buffer, int offsetInBytes, int alignment)
    {
        ulong remaining = ValidateBufferOffset(buffer, offsetInBytes);
        if (offsetInBytes % alignment != 0)
            throw new ArgumentException($"The offset must be a multiple of {alignment}.", nameof(offsetInBytes));
        return remaining;
    }

    private static void CheckSlot(int slot, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, count);
    }

    private static void CheckGroups(int groups, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(groups, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups, MaximumGroups, name);
    }

    private void BindHeap()
    {
        if (_heapBound) return;
        _commandList.SetDescriptorHeaps(_owner.ShaderResourceHeap);
        _heapBound = true;
    }
}
