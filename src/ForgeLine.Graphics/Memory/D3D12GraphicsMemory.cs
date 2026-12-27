using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // Frame data beyond this size goes through system memory, so that it cannot push textures out of graphics memory.
    private const ulong MaximumFrameDataOnCardBytes = 256 * 1024 * 1024;

    private D3D12MemoryPool? _meshMemory, _textureMemory, _frameDataMemory, _frameDataCardMemory, _computedMemory, _readbackMemory;

    public GraphicsMemoryUse MemoryUse
    {
        get
        {
            var plan = new GraphicsFramePlan(_surfaceLifecycle.Width, _surfaceLifecycle.Height, _configuration.BufferCount,
                _sceneOutput.Enabled, _directionalShadows.Resolution, resolutionScale: _sceneOutput.ResolutionScale);
            long targets = plan.TransientPayloadBytes + plan.Depth.PayloadBytes + (plan.OverlayDepth?.PayloadBytes ?? 0);
            GraphicsMemoryPoolUse system = _frameDataMemory!.Use, card = _frameDataCardMemory?.Use ?? default;
            return new(_meshMemory!.Use, _textureMemory!.Use,
                new(system.Heaps + card.Heaps, system.PlacedResources + card.PlacedResources, system.PlacedBytes + card.PlacedBytes,
                    system.HeapBytes + card.HeapBytes, system.OwnMemoryBytes + card.OwnMemoryBytes),
                _uploadResidentBytes, (ulong)targets, _computedMemory!.Use.HeldBytes + _readbackMemory!.Use.HeldBytes, _frameDataCardMemory is not null);
        }
    }

    private void OpenMemory()
    {
        _meshMemory = new(_device, HeapType.Default, HeapFlags.AllowOnlyBuffers, "Mesh");
        _textureMemory = new(_device, HeapType.Default, HeapFlags.AllowOnlyNonRenderTargetDepthStencilTextures, "Texture");
        _frameDataMemory = new(_device, HeapType.Upload, HeapFlags.AllowOnlyBuffers, "Frame Data");
        // Few and large, and compute passes may expect zeros. Compression also works best with memory of their own.
        _computedMemory = new(_device, HeapType.Default, HeapFlags.None, "Computed", shared: false);
        _readbackMemory = new(_device, HeapType.Readback, HeapFlags.None, "Readback", shared: false);
        var options = new FeatureDataD3D12Options16();
        if (_configuration.FrameDataOnCard &&
            _device.CheckFeatureSupport(Vortice.Direct3D12.Feature.Options16, ref options) && options.GPUUploadHeapSupported)
            _frameDataCardMemory = new(_device, HeapType.GpuUpload, HeapFlags.AllowOnlyBuffers, "Frame Data On Card");
    }

    private D3D12MemoryPool.PooledResource AllocateBuffer(GraphicsBufferDescription description)
    {
        var native = ResourceDescription.Buffer(description.SizeInBytes, description.Writable ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None);
        if (description.Memory == GraphicsBufferMemory.Readback) return _readbackMemory!.Create(native, ResourceStates.CopyDest);
        if (description.Memory == GraphicsBufferMemory.GpuLocal) return _computedMemory!.Create(native, ResourceStates.Common);
        if (description.Memory != GraphicsBufferMemory.Upload)
            throw new ArgumentOutOfRangeException(nameof(description), description.Memory, "Unsupported graphics buffer memory type.");

        D3D12MemoryPool.PooledResource? memory = null;
        if (_frameDataCardMemory is { } card && card.Use.HeldBytes + Math.Max(description.SizeInBytes, D3D12MemoryPool.BlockBytes) <= MaximumFrameDataOnCardBytes)
        {
            try { memory = card.Create(native, ResourceStates.Common); }
            catch (SharpGen.Runtime.SharpGenException) { /* The visible part of the graphics memory is full. System memory always works. */ }
        }
        memory ??= _frameDataMemory!.Create(native, ResourceStates.GenericRead);
        if (!memory.HasOldContent) return memory;
        try
        {
            // New buffers read as zero, also where another one was before.
            Span<byte> bytes = memory.Native.Map<byte>(0, checked((int)description.SizeInBytes));
            bytes.Clear();
            memory.Native.Unmap(0);
            return memory;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    // Every resource has returned its place before, because the retirement list is empty.
    private void ReleaseMemory()
    {
        _meshMemory?.Dispose();
        _textureMemory?.Dispose();
        _frameDataMemory?.Dispose();
        _frameDataCardMemory?.Dispose();
        _computedMemory?.Dispose();
        _readbackMemory?.Dispose();
    }
}
