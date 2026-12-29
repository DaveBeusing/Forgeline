using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // Clears need a second copy of the view outside the heap that shaders see. Both use the same index.
    private ID3D12DescriptorHeap? _clearViewHeap;
    private ID3D12CommandSignature? _drawSignature, _drawIndexedSignature, _dispatchSignature;
    private ulong _recordingNumber;

    /// <summary>Changes with every frame. Buffers return to their first state when a frame has run.</summary>
    internal ulong RecordingNumber => _recordingNumber;

    internal D3D12ComputeBindings ComputeBindings { get; } = new();

    internal ID3D12CommandSignature DrawSignature => _drawSignature ??=
        CreateSignature(IndirectArgumentType.Draw, GraphicsDrawArguments.SizeInBytes, "ForgeLine Draw Signature");
    internal ID3D12CommandSignature DrawIndexedSignature => _drawIndexedSignature ??=
        CreateSignature(IndirectArgumentType.DrawIndexed, GraphicsDrawIndexedArguments.SizeInBytes, "ForgeLine Indexed Draw Signature");
    internal ID3D12CommandSignature DispatchSignature => _dispatchSignature ??=
        CreateSignature(IndirectArgumentType.Dispatch, GraphicsDispatchArguments.SizeInBytes, "ForgeLine Dispatch Signature");

    public IGraphicsComputePipeline CreateComputePipeline(GraphicsComputePipelineDescription description)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        ID3D12RootSignature rootSignature = _device.CreateRootSignature(DescribeRootSignature(description));
        ID3D12PipelineState? pipelineState = null;
        try
        {
            rootSignature.Name = "ForgeLine Compute Root Signature";
            var state = new ComputePipelineStateDescription { RootSignature = rootSignature, ComputeShader = description.Shader.Data };
            pipelineState = _pipelineCache is { } cache
                ? cache.Create(_device, GraphicsPipelineKey.Create(description), state) : _device.CreateComputePipelineState(state);
            pipelineState.Name = "ForgeLine Compute Pipeline";
            var result = new D3D12ComputePipeline(this, description, rootSignature, pipelineState);
            _pipelinesCreated++;
            _pipelineCreationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            return result;
        }
        catch
        {
            pipelineState?.Dispose();
            rootSignature.Dispose();
            throw;
        }
    }

    public IGraphicsWritableTexture CreateWritableTexture(GraphicsWritableTextureDescription description)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        Format format = description.Format switch
        {
            GraphicsWritableTextureFormat.R32Float => Format.R32_Float,
            GraphicsWritableTextureFormat.R32Uint => Format.R32_UInt,
            GraphicsWritableTextureFormat.Rgba16Float => Format.R16G16B16A16_Float,
            GraphicsWritableTextureFormat.Rg11B10Float => Format.R11G11B10_Float,
            GraphicsWritableTextureFormat.Rgb10A2Unorm => Format.R10G10B10A2_UNorm,
            _ => Format.R8G8B8A8_UNorm
        };
        D3D12MemoryPool.PooledResource memory = _computedMemory!.Create(
            ResourceDescription.Texture2D(format, (uint)description.Width, (uint)description.Height, mipLevels: (ushort)description.MipCount,
                flags: ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);
        ID3D12Resource resource = memory.Native;
        var descriptors = new List<int>();
        try
        {
            resource.Name = $"ForgeLine Writable Texture {description.Width}x{description.Height} Mips={description.MipCount}";
            CreateView(-1, writable: false);
            for (int mip = 0; mip < description.MipCount; mip++)
            {
                CreateView(mip, writable: false);
                CreateView(mip, writable: true);
            }
            int[] owned = [.. descriptors];
            long bytes = 0;
            for (int mip = 0; mip < description.MipCount; mip++)
                bytes += (long)description.MipWidth(mip) * description.MipHeight(mip) * description.BytesPerPixel;
            GraphicsResourceRetirement.Resource lifetime = RegisterResource(() =>
            {
                memory.Dispose();
                foreach (int index in owned) _shaderResourceDescriptors.Release(index);
                _workDescriptors -= owned.Length;
            }, bytes);
            _workDescriptors += owned.Length;
            _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
            return new D3D12WritableTexture(this, description, resource, owned, lifetime);
        }
        catch
        {
            foreach (int index in descriptors) _shaderResourceDescriptors.Release(index);
            memory.Dispose();
            throw;
        }

        void CreateView(int mip, bool writable)
        {
            int index = _shaderResourceDescriptors.Allocate();
            descriptors.Add(index);
            if (writable)
                _device.CreateUnorderedAccessView(resource, null, new UnorderedAccessViewDescription
                {
                    Format = format, ViewDimension = UnorderedAccessViewDimension.Texture2D, Texture2D = new() { MipSlice = (uint)mip }
                }, ShaderView(index));
            else
                _device.CreateShaderResourceView(resource, new ShaderResourceViewDescription
                {
                    Format = format, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Texture2D,
                    Shader4ComponentMapping = ShaderComponentMapping.Default,
                    Texture2D = new() { MostDetailedMip = (uint)Math.Max(mip, 0), MipLevels = mip < 0 ? (uint)description.MipCount : 1 }
                }, ShaderView(index));
        }
    }

    /// <summary>Creates the two views that a clear needs. Returns their index.</summary>
    internal int CreateClearView(ID3D12Resource resource, ulong sizeInBytes)
    {
        _clearViewHeap ??= _device.CreateDescriptorHeap(new DescriptorHeapDescription(
            DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, ShaderResourceDescriptorCapacity));
        int index = _shaderResourceDescriptors.Allocate();
        _workDescriptors++;
        _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
        var view = new UnorderedAccessViewDescription
        {
            Format = Format.R32_Typeless, ViewDimension = UnorderedAccessViewDimension.Buffer,
            Buffer = new() { NumElements = checked((uint)(sizeInBytes / 4)), Flags = BufferUnorderedAccessViewFlags.Raw }
        };
        _device.CreateUnorderedAccessView(resource, null, view, ShaderView(index));
        _device.CreateUnorderedAccessView(resource, null, view, ClearView(index));
        return index;
    }

    internal void ReleaseClearView(int index)
    {
        _shaderResourceDescriptors.Release(index);
        _workDescriptors--;
    }

    internal CpuDescriptorHandle ClearView(int index) =>
        new(_clearViewHeap!.GetCPUDescriptorHandleForHeapStart(), index, _shaderResourceDescriptorSize);
    internal GpuDescriptorHandle ShaderViewHandle(int index) =>
        new(_shaderResourceHeap.GetGPUDescriptorHandleForHeapStart(), index, _shaderResourceDescriptorSize);
    private CpuDescriptorHandle ShaderView(int index) =>
        new(_shaderResourceHeap.GetCPUDescriptorHandleForHeapStart(), index, _shaderResourceDescriptorSize);

    public bool SupportsCompute => true;

    public bool MayUseEarlierFrames => !RecordsInput && !RecordsFrameEvidence;
    internal bool RecordsFrameEvidence => WorldBindingRecorder is not null || BoundInputTracker is not null || ActivePostFrameTape is not null;

    /// <summary>The recorded evidence of a frame describes only direct draws, so it cannot vouch for this work.</summary>
    internal void RejectFrameEvidence()
    {
        if (RecordsFrameEvidence)
            throw new NotSupportedException("Compute work and indirect draws cannot be recorded as frame evidence yet.");
    }

    internal void RecordIndirectDraws()
    {
        if (_particleRecorded && !_particleRecording && _passState.Current == GraphicsFramePass.World)
            throw new InvalidOperationException("Opaque world draws must precede particle submission.");
        if (!_shadowRecording) { _worldDrawRecorded = true; return; }
        // The number of casters is only known to the graphics card. One call counts as one draw, however many meshes it goes through.
        if (_shadowDraws >= MostShadowDraws)
            throw new InvalidOperationException("Directional shadow submissions exceed the selected quality budget.");
        _shadowDraws++;
    }

    private void ReleaseCompute()
    {
        _drawSignature?.Dispose();
        _drawIndexedSignature?.Dispose();
        _dispatchSignature?.Dispose();
        _clearViewHeap?.Dispose();
        _drawSignature = _drawIndexedSignature = _dispatchSignature = null;
        _clearViewHeap = null;
    }

    private ID3D12CommandSignature CreateSignature(IndirectArgumentType type, int stride, string name)
    {
        var description = new CommandSignatureDescription(stride, [new IndirectArgumentDescription { Type = type }]);
        ID3D12CommandSignature signature = _device.CreateCommandSignature<ID3D12CommandSignature>(description, null);
        signature.Name = name;
        return signature;
    }

    private static RootSignatureDescription1 DescribeRootSignature(GraphicsComputePipelineDescription description)
    {
        var parameters = new List<RootParameter1>();
        if (description.ConstantCount > 0)
            parameters.Add(new RootParameter1(new RootConstants(0, 0, (uint)description.ConstantCount), ShaderVisibility.All));
        for (int slot = 0; slot < description.BufferCount; slot++)
            parameters.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1((uint)slot, 0), ShaderVisibility.All));
        for (int slot = 0; slot < description.WritableBufferCount; slot++)
            parameters.Add(new RootParameter1(RootParameterType.UnorderedAccessView, new RootDescriptor1((uint)slot, 0), ShaderVisibility.All));
        for (int slot = 0; slot < description.TextureCount; slot++) AddTable(DescriptorRangeType.ShaderResourceView, slot);
        for (int slot = 0; slot < description.WritableTextureCount; slot++) AddTable(DescriptorRangeType.UnorderedAccessView, slot);
        return new RootSignatureDescription1(RootSignatureFlags.None, parameters.Count == 0 ? null : [.. parameters],
            [Sampler(0, Filter.MinMagMipLinear), Sampler(1, Filter.MinMagMipPoint)]);

        void AddTable(DescriptorRangeType type, int slot) => parameters.Add(new RootParameter1(
            new RootDescriptorTable1(new DescriptorRange1(type, 1, (uint)slot, 1)), ShaderVisibility.All));
        static StaticSamplerDescription Sampler(int register, Filter filter) => new((uint)register, filter,
            TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp, maxAnisotropy: 1,
            comparisonFunction: ComparisonFunction.Never, shaderVisibility: ShaderVisibility.All);
    }
}

/// <summary>What the next dispatch reads and writes. One frame is recorded at a time, so the device keeps one of these.</summary>
internal sealed class D3D12ComputeBindings
{
    internal const int Slots = GraphicsComputePipelineDescription.MaximumSlots;
    internal readonly D3D12GraphicsBuffer?[] Buffers = new D3D12GraphicsBuffer?[Slots];
    internal readonly ulong[] BufferAddresses = new ulong[Slots];
    internal readonly D3D12GraphicsBuffer?[] WritableBuffers = new D3D12GraphicsBuffer?[Slots];
    internal readonly ulong[] WritableBufferAddresses = new ulong[Slots];
    // Textures from files are always readable and need only to be known.
    internal readonly object?[] Textures = new object?[Slots];
    internal readonly GpuDescriptorHandle[] TextureViews = new GpuDescriptorHandle[Slots];
    internal readonly int?[] TextureMips = new int?[Slots];
    internal readonly D3D12WritableTexture?[] WritableTextures = new D3D12WritableTexture?[Slots];
    internal readonly int[] WritableTextureMips = new int[Slots];
    internal bool Constants;

    internal void Clear()
    {
        Array.Clear(Buffers); Array.Clear(WritableBuffers); Array.Clear(Textures); Array.Clear(TextureMips);
        Array.Clear(WritableTextures); Array.Clear(WritableTextureMips);
        Constants = false;
    }
}
