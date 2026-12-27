using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed class D3D12GraphicsBuffer : IGraphicsBuffer
{
    private ID3D12Resource? _resource;
    private ResourceStates _state;
    private ulong _stateRecording;
    private bool _written;
    private int _clearView = -1;
    private MappedUpload? _mapped;
    internal GraphicsResourceRetirement.Resource Lifetime { get; }

    internal D3D12GraphicsBuffer(
        D3D12GraphicsDevice owner,
        GraphicsBufferDescription description,
        D3D12MemoryPool.PooledResource memory)
    {
        ID3D12Resource resource = memory.Native;
        Owner = owner;
        Description = description;
        _resource = resource;
        try { Lifetime = owner.RegisterResource(() =>
            {
                memory.Dispose();
                if (_clearView >= 0) owner.ReleaseClearView(_clearView);
            }, checked((long)description.SizeInBytes)); }
        catch { memory.Dispose(); throw; }
        try { owner.RegisterBoundBuffer(Lifetime, description); }
        catch
        {
            try { owner.RetireResource(Lifetime); } catch { }
            _resource = null;
            throw;
        }
    }

    public GraphicsBufferDescription Description { get; }

    internal D3D12GraphicsDevice Owner { get; }

    internal ID3D12Resource Resource =>
        _resource ?? throw new ObjectDisposedException(nameof(D3D12GraphicsBuffer));

    internal int ClearView => _clearView >= 0 ? _clearView : _clearView = Owner.CreateClearView(Resource, Description.SizeInBytes);

    internal void UseForReading(ID3D12GraphicsCommandList commands) => Use(commands, ResourceStates.GenericRead);
    internal void UseForWriting(ID3D12GraphicsCommandList commands) => Use(commands, ResourceStates.UnorderedAccess);
    internal void UseForCopy(ID3D12GraphicsCommandList commands) => Use(commands, ResourceStates.CopyDest);

    // Other buffers are never written by a shader and need no change of state.
    private void Use(ID3D12GraphicsCommandList commands, ResourceStates state)
    {
        if (!Description.Writable) return;
        if (_stateRecording != Owner.RecordingNumber)
        {
            _stateRecording = Owner.RecordingNumber;
            _state = ResourceStates.Common;
            _written = false;
        }
        if (_state != state) commands.ResourceBarrierTransition(Resource, _state, state);
        else if (_written) commands.ResourceBarrierUnorderedAccessView(Resource);
        _state = state;
        _written = state == ResourceStates.UnorderedAccess;
    }

    public void GetData<T>(Span<T> data, int offsetInBytes = 0)
        where T : unmanaged
    {
        Owner.ValidateWrite(Lifetime);
        if (Description.Memory != GraphicsBufferMemory.Readback)
            throw new InvalidOperationException("Only readback buffers can be read.");
        ArgumentOutOfRangeException.ThrowIfNegative(offsetInBytes);
        if (checked((ulong)offsetInBytes + (ulong)MemoryMarshal.AsBytes(data).Length) > Description.SizeInBytes)
            throw new ArgumentException("The data reaches beyond the end of the buffer.", nameof(data));
        if (!data.IsEmpty) Resource.GetData(data, offsetInBytes);
    }

    public Memory<byte> MapForWriting(int sizeInBytes)
    {
        Owner.ValidateWrite(Lifetime);
        if (Description.Memory != GraphicsBufferMemory.Upload)
            throw new InvalidOperationException("Only CPU-visible upload buffers can be written directly.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sizeInBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((ulong)sizeInBytes, Description.SizeInBytes);
        // A capture wants to see every value, and this memory must not be read back.
        if (Owner.RecordsInput) return default;
        return (_mapped ??= new MappedUpload(Resource, checked((int)Math.Min(Description.SizeInBytes, int.MaxValue)))).Memory[..sizeInBytes];
    }

    // Upload memory may stay mapped as long as the resource lives.
    private sealed unsafe class MappedUpload : MemoryManager<byte>
    {
        private readonly byte* _start;
        private readonly int _size;

        internal MappedUpload(ID3D12Resource resource, int size)
        {
            void* start = null;
            // The processor only writes.
            resource.Map(0, new Vortice.Direct3D12.Range(0, 0), &start).CheckError();
            _start = (byte*)start;
            _size = size;
        }

        public override Span<byte> GetSpan() => new(_start, _size);
        public override MemoryHandle Pin(int elementIndex = 0) => new(_start + elementIndex);
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    public void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0)
        where T : unmanaged
    {
        Owner.ValidateWrite(Lifetime);
        if (Description.Memory != GraphicsBufferMemory.Upload)
        {
            throw new InvalidOperationException(
                "Only CPU-visible upload buffers can be written directly.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(offsetInBytes);

        ulong byteCount = checked((ulong)MemoryMarshal.AsBytes(data).Length);
        ulong end = checked((ulong)offsetInBytes + byteCount);
        if (end > Description.SizeInBytes)
        {
            throw new ArgumentException(
                "The source data exceeds the graphics buffer bounds.",
                nameof(data));
        }

        if (data.IsEmpty)
        {
            return;
        }

        if (Owner.BoundInputTracker is not null)
        {
            using var frozen = Owner.FreezeBoundSource(MemoryMarshal.AsBytes(data));
            var consumed = MemoryMarshal.Cast<byte, T>(frozen.Bytes);
            Resource.SetData(consumed, offsetInBytes);
            Owner.RecordCaptureInput(frozen.Bytes);
            Owner.RecordBoundWrite(Lifetime, offsetInBytes, frozen.Bytes, Unsafe.SizeOf<T>());
        }
        else
        {
            Resource.SetData(data, offsetInBytes);
            Owner.RecordCaptureInput(MemoryMarshal.AsBytes(data));
        }
    }

    public void Dispose()
    {
        Owner.RetireResource(Lifetime);
        _resource = null;
        _mapped = null;
    }
}
