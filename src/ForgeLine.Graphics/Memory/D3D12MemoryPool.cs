using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

/// <summary>
/// Places buffers or textures of one kind in shared heaps. Large resources get memory of their own, because they
/// would leave large gaps behind.
/// </summary>
internal sealed class D3D12MemoryPool : IDisposable
{
    internal const ulong BlockBytes = 8 * 1024 * 1024, LargestPlacedBytes = BlockBytes / 8;
    private const ulong Alignment = 65_536, SmallTextureAlignment = 4_096;

    private readonly ID3D12Device _device;
    private readonly HeapType _type;
    private readonly bool _shared;
    private readonly GraphicsMemoryBlocks _blocks;
    private readonly List<ID3D12Heap?> _heaps = [];

    /// <param name="contents">Buffers and textures need separate heaps on some hardware.</param>
    /// <param name="shared">Without shared heaps every resource gets memory of its own and always starts with zeros.</param>
    internal D3D12MemoryPool(ID3D12Device device, HeapType type, HeapFlags contents, string name, bool shared = true)
    {
        _device = device;
        _shared = shared;
        _type = type;
        _blocks = new(BlockBytes, index =>
        {
            ID3D12Heap heap = device.CreateHeap<ID3D12Heap>(new HeapDescription(BlockBytes, type, Alignment, contents));
            heap.Name = $"ForgeLine {name} Memory {index}";
            while (_heaps.Count <= index) _heaps.Add(null);
            _heaps[index] = heap;
        }, index =>
        {
            _heaps[index]!.Dispose();
            _heaps[index] = null;
        });
    }

    internal long LiveCount { get; private set; }
    internal ulong OwnMemoryBytes { get; private set; }
    internal GraphicsMemoryPoolUse Use => new(_blocks.BlockCount, _blocks.PlaceCount, _blocks.UsedBytes, _blocks.TotalBytes, OwnMemoryBytes);

    internal PooledResource Create(ResourceDescription description, ResourceStates state)
    {
        if (_shared && IsSmallTexture(description)) description.Alignment = SmallTextureAlignment;
        ResourceAllocationInfo size = _device.GetResourceAllocationInfo(0, description);
        if (size.SizeInBytes is 0 or ulong.MaxValue)
            throw new GraphicsDeviceException("The graphics device rejected the description of a resource.", "resource-description");
        if (!_shared || size.SizeInBytes > LargestPlacedBytes)
        {
            ID3D12Resource own = _device.CreateCommittedResource(_type, description, state);
            OwnMemoryBytes += size.SizeInBytes;
            LiveCount++;
            return new(this, own, null, size.SizeInBytes);
        }

        GraphicsMemoryBlocks.Place place = _blocks.Take(size.SizeInBytes, size.Alignment);
        try
        {
            ID3D12Resource resource = _device.CreatePlacedResource<ID3D12Resource>(_heaps[place.Block]!, place.Offset, description, state, null);
            LiveCount++;
            return new(this, resource, place, size.SizeInBytes);
        }
        catch
        {
            _blocks.Return(place);
            throw;
        }
    }

    /// <summary>All resources of this pool must be released before.</summary>
    public void Dispose() => _blocks.Clear();

    private void Release(PooledResource resource)
    {
        resource.Native.Dispose();
        LiveCount--;
        if (resource.Place is { } place) _blocks.Return(place);
        else OwnMemoryBytes -= resource.Bytes;
    }

    /// <summary>A texture whose first level fits into 16 tiles of 4 KiB may start at any multiple of 4 KiB.</summary>
    private static bool IsSmallTexture(in ResourceDescription description)
    {
        if (description.Dimension != ResourceDimension.Texture2D || description.Flags != ResourceFlags.None) return false;
        // All formats of immutable textures with four bytes per pixel have tiles of 32 pixels, the others of 64.
        ulong tile = description.Format is Vortice.DXGI.Format.R8G8B8A8_UNorm or Vortice.DXGI.Format.R8G8B8A8_UNorm_SRgb ? 32UL : 64UL;
        return (description.Width + tile - 1) / tile * ((description.Height + tile - 1) / tile) <= 16;
    }

    /// <summary>A resource together with the place that it returns when it is released.</summary>
    internal sealed class PooledResource(D3D12MemoryPool pool, ID3D12Resource native, GraphicsMemoryBlocks.Place? place, ulong bytes) : IDisposable
    {
        private bool _disposed;
        internal ID3D12Resource Native { get; } = native;
        internal GraphicsMemoryBlocks.Place? Place { get; } = place;
        internal ulong Bytes { get; } = bytes;
        /// <summary>Another resource used this memory before, so it does not start with zeros.</summary>
        internal bool HasOldContent => Place is { UsedBefore: true };

        /// <summary>The graphics card must be finished with the resource.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            pool.Release(this);
        }
    }
}
