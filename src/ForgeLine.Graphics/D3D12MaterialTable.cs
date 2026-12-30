using System.Runtime.InteropServices;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

// All materials stand in one buffer, and all textures in the one descriptor heap that is bound anyway. A pipeline that
// uses the table gets both once. Shaders then find everything by number.
internal sealed partial class D3D12GraphicsDevice
{
    internal const int MaterialCapacity = 4_096;
    /// <summary>What the table adds to a root signature: the address of the buffer and one descriptor table.</summary>
    internal const int MaterialTableRootWords = 3;
    private readonly GraphicsMaterialEntry[] _materialEntries = new GraphicsMaterialEntry[MaterialCapacity];
    private readonly D3D12DescriptorAllocator _materialNumbers = new(MaterialCapacity);
    private D3D12GraphicsBuffer? _materialBuffer;
    private ID3D12Resource?[]? _materialUploads;
    private int _emptyTexture = -1;
    private int _firstChangedMaterial = int.MaxValue, _lastChangedMaterial = -1;

    internal int MaterialCount => _materialNumbers.UsedCount;

    internal ReadOnlySpan<GraphicsMaterialEntry> MaterialEntries => _materialEntries;

    /// <summary>The empty texture. Free entries point to it, so that a wrong number never shows an old picture.</summary>
    internal uint EmptyTexture => checked((uint)_emptyTexture);

    public IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description)
    {
        ThrowIfDisposed();
        VerifyOwner();
        GraphicsMaterialEntry entry = Describe(description);
        EnsureMaterialTable();
        int index;
        try { index = _materialNumbers.Allocate(); }
        catch (GraphicsDeviceException exception) { throw new GraphicsDeviceException($"All {MaterialCapacity} materials are in use.", exception); }
        ChangeMaterial(index, entry);
        return new D3D12GraphicsMaterial(this, index, description);
    }

    internal void UpdateMaterial(int index, GraphicsMaterialDescription description)
    {
        ThrowIfDisposed();
        VerifyOwner();
        ChangeMaterial(index, Describe(description));
    }

    internal void ReleaseMaterial(int index)
    {
        if (_disposed) return;
        ChangeMaterial(index, FreeMaterial);
        _materialNumbers.Release(index);
    }

    private GraphicsMaterialEntry FreeMaterial => new(EmptyTexture, EmptyTexture, EmptyTexture, EmptyTexture, default, 0, 0, 0, default);

    private void ChangeMaterial(int index, in GraphicsMaterialEntry entry)
    {
        _materialEntries[index] = entry;
        _firstChangedMaterial = Math.Min(_firstChangedMaterial, index);
        _lastChangedMaterial = Math.Max(_lastChangedMaterial, index);
    }

    private GraphicsMaterialEntry Describe(GraphicsMaterialDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        return new(Number(description.BaseColor), Number(description.Normal), Number(description.Orm), Number(description.Emissive),
            description.UvScale, description.Roughness, description.Metallic, description.EmissiveStrength, description.UvOffset,
            (description.TeamColor ? 1u << 31 : 0) | (description.FineSurfaces is { } fine ? Number(fine) + 1 : 0));

        uint Number(IGraphicsTexture texture)
        {
            if (texture is not D3D12GraphicsTexture native || !ReferenceEquals(native.Owner, this))
                throw new ArgumentException("The graphics texture was not created by this graphics device.", nameof(description));
            native.Lifetime.ThrowIfDisposed();
            return checked((uint)native.DescriptorIndex);
        }
    }

    private void EnsureMaterialTable()
    {
        if (_materialBuffer is not null) return;
        _emptyTexture = _shaderResourceDescriptors.Allocate();
        _workDescriptors++;
        _peakShaderResourceDescriptorsUsed = Math.Max(_peakShaderResourceDescriptorsUsed, _shaderResourceDescriptors.UsedCount);
        _device.CreateShaderResourceView(null, new ShaderResourceViewDescription
        {
            Format = Vortice.DXGI.Format.R8G8B8A8_UNorm, ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Texture2D,
            Shader4ComponentMapping = ShaderComponentMapping.Default, Texture2D = new Texture2DShaderResourceView { MipLevels = 1 }
        }, new CpuDescriptorHandle(_shaderResourceHeap.GetCPUDescriptorHandleForHeapStart(), _emptyTexture, _shaderResourceDescriptorSize));
        _materialUploads = new ID3D12Resource?[_configuration.BufferCount];
        _materialBuffer = (D3D12GraphicsBuffer)CreateBuffer(new(MaterialCapacity * GraphicsMaterialEntry.SizeInBytes) { Writable = true });
        for (int i = 0; i < MaterialCapacity; i++) _materialEntries[i] = FreeMaterial;
        _firstChangedMaterial = 0; _lastChangedMaterial = MaterialCapacity - 1;
    }

    private void ReleaseMaterialTable()
    {
        foreach (ID3D12Resource? upload in _materialUploads ?? []) upload?.Dispose();
        _materialUploads = null;
    }

    /// <summary>Gives the pipeline that was just set the materials and all textures.</summary>
    internal void BindMaterialTable(D3D12GraphicsPipeline pipeline)
    {
        EnsureMaterialTable();
        // Nobody names the textures of a draw any more, so everything that was handed to the copy queue has to be there.
        for (int i = 0; i < _uploadBatches.Length; i++)
            if (_uploadBatches[i] is { HasTextures: true, Destinations.Count: > 0 } batch) MakeUploadVisible(batch);
        UseResource(_materialBuffer!.Lifetime);
        CopyChangedMaterials();
        _materialBuffer.UseForReading(_commandList);
        uint root = checked((uint)MaterialTableRoot(pipeline.Description));
        _commandList.SetDescriptorHeaps(_shaderResourceHeap);
        _commandList.SetGraphicsRootShaderResourceView(root, _materialBuffer.Resource.GPUVirtualAddress);
        _commandList.SetGraphicsRootDescriptorTable(root + 1, _shaderResourceHeap.GetGPUDescriptorHandleForHeapStart());
    }

    internal static int MaterialTableRoot(GraphicsPipelineDescription description) =>
        (description.VertexRootConstantCount > 0 ? 1 : 0) + description.PixelTextureCount +
        (description.DirectionalShadowReceiver ? 2 : 0) + (description.SceneDepthReceiver ? 1 : 0) + (description.SceneColorReceiver ? 1 : 0) + (description.LocalLightReceiver ? description.SceneDepthReceiver ? 2 : 1 : 0);

    internal static int VertexShaderBufferRoot(GraphicsPipelineDescription description) => MaterialTableRoot(description) + (description.MaterialTable ? 2 : 0);

    // The copy runs between the frames that read the old and the new entries, so an entry may change at any time.
    private void CopyChangedMaterials()
    {
        if (_lastChangedMaterial < 0) return;
        int offset = _firstChangedMaterial * GraphicsMaterialEntry.SizeInBytes;
        Span<GraphicsMaterialEntry> changed = _materialEntries.AsSpan(_firstChangedMaterial, _lastChangedMaterial - _firstChangedMaterial + 1);
        ID3D12Resource upload = _materialUploads![_frameIndex] ??= _device.CreateCommittedResource(HeapType.Upload,
            ResourceDescription.Buffer(MaterialCapacity * GraphicsMaterialEntry.SizeInBytes), ResourceStates.GenericRead);
        upload.SetData<GraphicsMaterialEntry>(changed, offset);
        RecordCaptureInput(MemoryMarshal.AsBytes(changed));
        _materialBuffer!.UseForCopy(_commandList);
        _commandList.CopyBufferRegion(_materialBuffer.Resource, (ulong)offset, upload, (ulong)offset, (ulong)(changed.Length * GraphicsMaterialEntry.SizeInBytes));
        _firstChangedMaterial = int.MaxValue; _lastChangedMaterial = -1;
    }

    /// <summary>Any frame that bound the table may have read any texture, so they stay until that frame is finished.</summary>
    private void KeepForTable(GraphicsResourceRetirement.Resource resource)
    {
        if (_materialBuffer?.Lifetime is not { } table || ReferenceEquals(table, resource)) return;
        if (table.Recording && !resource.Recording) _resources.Use(resource);
        else resource.LastUseFence = Math.Max(resource.LastUseFence, table.LastUseFence);
    }

    private sealed class D3D12GraphicsMaterial : IGraphicsMaterial
    {
        private readonly D3D12GraphicsDevice _owner;
        private readonly GraphicsResourceRetirement.Resource _lifetime;

        internal D3D12GraphicsMaterial(D3D12GraphicsDevice owner, int index, GraphicsMaterialDescription description)
        {
            _owner = owner; Index = index; Description = description;
            _lifetime = owner.RegisterResource(() => owner.ReleaseMaterial(index));
        }

        public int Index { get; }
        public GraphicsMaterialDescription Description { get; private set; }

        public void Update(GraphicsMaterialDescription description)
        {
            _lifetime.ThrowIfDisposed();
            _owner.UpdateMaterial(Index, description);
            Description = description;
        }

        public void Dispose()
        {
            if (_lifetime.IsDisposed) return;
            _owner.KeepForTable(_lifetime);
            _owner.RetireResource(_lifetime);
        }
    }
}
