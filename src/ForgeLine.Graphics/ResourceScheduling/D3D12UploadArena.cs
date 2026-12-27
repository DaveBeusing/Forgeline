using ForgeLine.Graphics.RenderContracts;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private readonly UploadBatch?[] _uploadBatches = new UploadBatch[UploadArenaLimits.SlotCount];
    private readonly PlacedSubresourceFootPrint[] _uploadLayouts = new PlacedSubresourceFootPrint[32];
    private readonly uint[] _uploadRows = new uint[32];
    private readonly ulong[] _uploadRowSizes = new ulong[32];
    private int _activeUploadBatch = -1;
    // Uploads run on their own queue next to the drawing. Its fence counts separately from the frame fence.
    private ID3D12CommandQueue? _copyQueue;
    private ID3D12Fence? _copyFence;
    private ulong _nextCopyFence = 1;
    private long _frameUploadBytes, _frameUploadTicks;
    private long _uploadAllocations, _uploadTransfers, _uploadSubmissions, _uploadBackpressureWaits, _uploadQueueWaits, _uploadBytes;
    private ulong _uploadResidentBytes, _uploadPeakResidentBytes;
    private readonly bool _staticUploadFallback = Environment.GetEnvironmentVariable("FORGELINE_STATIC_BUFFER_UPLOAD_FALLBACK") == "1";
    internal Action<SchedulingOperation>? SchedulingFailureInjection { get; set; }
    private void InjectSchedulingFailure(SchedulingOperation operation) => SchedulingFailureInjection?.Invoke(operation);

    public long UploadBytesLeft
    {
        get
        {
            ThrowIfDisposed();
            if (_frameUploadTicks >= UploadArenaLimits.FrameTicks || _frameUploadBytes >= UploadArenaLimits.FrameBytes) return 0;
            // With a free slot in reserve the next upload cannot run into copies that are still going on.
            ulong completed = GetCompletedFence(_copyFence!);
            for (int i = 0; i < UploadArenaLimits.NormalSlots; i++)
                if (i != _activeUploadBatch && (_uploadBatches[i] is not { } batch || UploadArenaLimits.CanReset(batch.Fence, completed)))
                    return UploadArenaLimits.FrameBytes - _frameUploadBytes;
            return 0;
        }
    }

    private void OpenCopyQueue()
    {
        _copyQueue = _device.CreateCommandQueue(CommandListType.Copy);
        _copyQueue.Name = "ForgeLine Copy Queue";
        _copyFence = _device.CreateFence(0);
        _copyFence.Name = "ForgeLine Copy Fence";
    }

    internal UploadArenaDiagnostics UploadDiagnostics
    {
        get
        {
            VerifyOwner();
            int slots = 0;
            foreach (UploadBatch? batch in _uploadBatches) if (batch is not null) slots++;
            return new(slots, _uploadResidentBytes, _uploadPeakResidentBytes, _uploadAllocations,
                _uploadTransfers, _uploadSubmissions, _uploadBackpressureWaits, _uploadBytes,
                _memoryBudgetSampled ? System.Diagnostics.Stopwatch.GetElapsedTime(_memoryBudgetSampleTimestamp).TotalMilliseconds : null)
            { QueueWaits = _uploadQueueWaits };
        }
    }

    public IGraphicsBuffer CreateInitializedStaticBuffer(InitializedStaticBufferDescription description, ReadOnlySpan<byte> initialData)
    {
        ThrowIfDisposed();
        description.Validate(initialData.Length);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_staticUploadFallback)
        {
            IGraphicsBuffer fallback = CreateBuffer(new(description.SizeInBytes, GraphicsBufferMemory.Upload));
            try
            {
                fallback.SetData(initialData);
                if (_boundInputTracker is { } tracker && fallback is D3D12GraphicsBuffer actual)
                    tracker.Commit(actual.Lifetime, path: "initialized-static-upload-fallback", usage: description.Usage.ToString());
                return fallback;
            }
            catch { fallback.Dispose(); throw; }
        }
        using var frozenSource = _boundInputTracker is null ? null : new GraphicsBoundFrozenSource(initialData);
        ReadOnlySpan<byte> consumed = frozenSource is null ? initialData : frozenSource.Bytes;
        _ = UploadArenaLimits.Capacity(description.SizeInBytes);
        // Buffers start in COMMON. Copying promotes them, and so does their first use as vertices or indices.
        D3D12MemoryPool.PooledResource memory = _meshMemory!.Create(ResourceDescription.Buffer(description.SizeInBytes), ResourceStates.Common);
        ID3D12Resource resource = memory.Native;
        _buffersCreated++;
        var buffer = new D3D12GraphicsBuffer(this, new(description.SizeInBytes, GraphicsBufferMemory.GpuLocal), memory);
        try
        {
            UploadBatch batch = AcquireUploadBatch(description.SizeInBytes);
            ulong offset = UploadArenaLimits.Align(batch.Used);
            InjectSchedulingFailure(SchedulingOperation.MapUpload);
            Span<byte> mapped = batch.Upload.Map<byte>(0, checked((int)batch.Capacity));
            try { consumed.CopyTo(mapped.Slice(checked((int)offset), consumed.Length)); }
            finally { batch.Upload.Unmap(0); }
            batch.Commands.CopyBufferRegion(resource, 0, batch.Upload, offset, description.SizeInBytes);
            FinishUploadTransfer(batch, buffer.Lifetime, offset + description.SizeInBytes, description.SizeInBytes);
            RecordCaptureInput(consumed);
            if (_boundInputTracker is { } tracker)
            {
                tracker.Write(buffer.Lifetime, "initialized-static", 0, (ulong)consumed.Length, 1,
                    frozenSource!.Sha256, (ulong)consumed.Length, tracker.Pending(buffer.Lifetime));
                tracker.Commit(buffer.Lifetime, path: "initialized-static-gpu-local", usage: description.Usage.ToString());
            }
            _frameUploadTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            return buffer;
        }
        catch { buffer.Dispose(); throw; }
    }

    private UploadBatch AcquireUploadBatch(ulong bytes)
    {
        ulong capacity = UploadArenaLimits.Capacity(bytes);
        if (_activeUploadBatch >= 0)
        {
            UploadBatch active = _uploadBatches[_activeUploadBatch]!;
            if (UploadArenaLimits.CanAppend(active.Used, active.Capacity, bytes, active.Destinations.Count)) return active;
            FlushUploads();
        }
        RetireFinishedUploads();
        ulong completed = GetCompletedFence(_copyFence!);
        int first = bytes > UploadArenaLimits.NormalBytes ? UploadArenaLimits.NormalSlots : 0;
        int end = first == 0 ? UploadArenaLimits.NormalSlots : UploadArenaLimits.SlotCount;
        int selected = -1;
        for (int i = first; i < end; i++)
        {
            if (_uploadBatches[i] is not { } existing || UploadArenaLimits.CanReset(existing.Fence, completed)) { selected = i; break; }
        }
        if (selected < 0)
        {
            selected = first;
            for (int i = first + 1; i < end; i++)
                if (_uploadBatches[i]!.Fence < _uploadBatches[selected]!.Fence) selected = i;
            _uploadBackpressureWaits++;
            WaitForUpload(_uploadBatches[selected]!.Fence);
            RetireFinishedUploads();
            completed = GetCompletedFence(_copyFence!);
            _resources.Collect(GetCompletedFence());
        }
        UploadBatch? batch = _uploadBatches[selected];
        if (batch is not null && !UploadArenaLimits.CanReset(batch.Fence, completed))
            throw new GraphicsDeviceException("Upload slot has no completed retirement fence.", "upload-not-retired");
        if (batch is null)
        {
            InjectSchedulingFailure(SchedulingOperation.AllocateUpload);
            batch = new UploadBatch(_device, capacity);
            _uploadBatches[selected] = batch;
            _uploadResidentBytes += capacity;
            _uploadAllocations++;
        }
        else if (batch.Capacity < capacity)
        {
            InjectSchedulingFailure(SchedulingOperation.AllocateUpload);
            ID3D12Resource replacement = _device.CreateCommittedResource(HeapType.Upload,
                ResourceDescription.Buffer(capacity), ResourceStates.GenericRead);
            _uploadResidentBytes += capacity - batch.Capacity;
            batch.Upload.Dispose();
            batch.Upload = replacement;
            batch.Capacity = capacity;
            _uploadAllocations++;
        }
        _uploadPeakResidentBytes = Math.Max(_uploadPeakResidentBytes, _uploadResidentBytes);
        batch.Allocator.Reset();
        batch.Commands.Reset(batch.Allocator);
        batch.Used = 0;
        batch.HasTextures = false;
        // The copy may have finished only after the last look, so its resources are still marked as written.
        ReleaseDestinations(batch, 0);
        batch.ProvenanceGeneration = _boundInputTracker?.NewBatch() ?? 0;
        batch.ProvenanceSlot = selected;
        _activeUploadBatch = selected;
        return batch;
    }

    private void FinishUploadTransfer(UploadBatch batch, GraphicsResourceRetirement.Resource lifetime, ulong used, ulong bytes)
    {
        lifetime.Recording = true;
        lifetime.Upload = batch;
        batch.Destinations.Add(lifetime);
        batch.Used = used;
        _uploadTransfers++;
        _uploadBytes = checked(_uploadBytes + (long)bytes);
        _frameUploadBytes += (long)bytes;
        _boundInputTracker?.Queue(lifetime, batch.ProvenanceSlot, batch.ProvenanceGeneration, used - bytes, bytes);
    }

    private void FlushUploads(bool provenanceCleanup = false)
    {
        if (_activeUploadBatch < 0)
        {
            if (!provenanceCleanup) _boundInputTracker?.VerifyAvailable();
            return;
        }
        UploadBatch batch = _uploadBatches[_activeUploadBatch]!;
        _activeUploadBatch = -1;
        string provenanceStage = "close";
        Exception? provenanceFailure = _boundInputTracker is { IsInvalid: true }
            ? new InvalidOperationException("Bound input observer is unavailable; native upload bookkeeping is retained.") : null;
        bool observeProvenance = _boundInputTracker is { IsInvalid: false };
        try
        {
            InjectSchedulingFailure(SchedulingOperation.CloseUpload);
            batch.Commands.Close();
            if (batch.Destinations.Count == 0) return;
            // Unknown completion remains unresettable if Execute succeeds but Signal fails.
            batch.Fence = ulong.MaxValue;
            provenanceStage = "execute";
            InjectSchedulingFailure(SchedulingOperation.ExecuteUpload);
            _copyQueue!.ExecuteCommandList(batch.Commands);
            if (observeProvenance)
                try { _boundInputTracker!.UploadState(batch.ProvenanceSlot, batch.ProvenanceGeneration, "execute-returned"); }
                catch (Exception error) { _boundInputTracker!.Invalidate(); provenanceFailure = error; }
            provenanceStage = "signal";
            InjectSchedulingFailure(SchedulingOperation.SignalUpload);
            ulong fence = _nextCopyFence++;
            CheckResult(_copyQueue.Signal(_copyFence!, fence), "upload-signal-failed");
            batch.Fence = fence;
            if (observeProvenance)
                try { _boundInputTracker!.UploadState(batch.ProvenanceSlot, batch.ProvenanceGeneration, "signaled", fence); }
                catch (Exception error) { _boundInputTracker!.Invalidate(); provenanceFailure ??= error; }
            _uploadSubmissions++;
        }
        catch (Exception exception)
        {
            if (observeProvenance)
                try { _boundInputTracker!.UploadState(batch.ProvenanceSlot, batch.ProvenanceGeneration, "failed", failure: provenanceStage); } catch { _boundInputTracker!.Invalidate(); }
            _submissionFaultCount++;
            _failure = exception as GraphicsDeviceException ?? new GraphicsDeviceException("Upload submission failed.", exception);
            throw;
        }
        // Observer refusal cannot suppress the existing native Signal/bookkeeping.
        if (provenanceFailure is not null && !provenanceCleanup)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(provenanceFailure).Throw();
    }

    /// <summary>The frame being recorded reads a resource of this upload. If the copy still runs, the graphics queue waits for it.</summary>
    private void MakeUploadVisible(UploadBatch batch)
    {
        if (_activeUploadBatch >= 0 && ReferenceEquals(_uploadBatches[_activeUploadBatch], batch)) FlushUploads();
        ulong lastUse = 0;
        if (GetCompletedFence(_copyFence!) < batch.Fence)
        {
            CheckResult(_commandQueue.Wait(_copyFence!, batch.Fence), "upload-wait-failed");
            _uploadQueueWaits++;
            // The next signal of the graphics queue comes after this wait, so it also proves the copy.
            lastUse = _nextFenceValue;
        }
        ReleaseDestinations(batch, lastUse);
    }

    /// <summary>Resources whose copy is complete can be read, and released, without any wait.</summary>
    private void RetireFinishedUploads()
    {
        ulong? completed = null;
        for (int i = 0; i < _uploadBatches.Length; i++)
        {
            if (i == _activeUploadBatch || _uploadBatches[i] is not { Destinations.Count: > 0 } batch) continue;
            completed ??= GetCompletedFence(_copyFence!);
            if (UploadArenaLimits.CanReset(batch.Fence, completed.Value)) ReleaseDestinations(batch, 0);
        }
    }

    private static void ReleaseDestinations(UploadBatch batch, ulong lastUse)
    {
        foreach (GraphicsResourceRetirement.Resource destination in batch.Destinations)
        {
            destination.LastUseFence = Math.Max(destination.LastUseFence, lastUse);
            destination.Recording = false;
            destination.Upload = null;
        }
        batch.Destinations.Clear();
    }

    private void WaitForUpload(ulong fence) => WaitForFence(_copyFence!, fence);

    /// <summary>Waits until the copy queue is empty, even if the signal of an earlier upload failed.</summary>
    private void FinishAllUploads()
    {
        if (_copyQueue is null || _uploadTransfers == 0) return;
        ulong fence = _nextCopyFence++;
        CheckResult(_copyQueue.Signal(_copyFence!, fence), "upload-signal-failed");
        WaitForUpload(fence);
        foreach (UploadBatch? batch in _uploadBatches)
        {
            if (batch is null) continue;
            batch.Fence = Math.Min(batch.Fence, fence);
            ReleaseDestinations(batch, 0);
        }
    }

    private void ReleaseUploadArena()
    {
        foreach (UploadBatch? batch in _uploadBatches) batch?.Dispose();
        Array.Clear(_uploadBatches);
        _uploadResidentBytes = 0;
        _copyFence?.Dispose();
        _copyQueue?.Dispose();
    }

    private sealed class UploadBatch : IDisposable
    {
        internal ID3D12Resource Upload;
        internal readonly ID3D12CommandAllocator Allocator;
        internal readonly ID3D12GraphicsCommandList Commands;
        internal readonly List<GraphicsResourceRetirement.Resource> Destinations = new(UploadArenaLimits.MaximumTransfersPerBatch);
        internal ulong Capacity, Used, Fence;
        internal int ProvenanceSlot;
        internal bool HasTextures;
        internal ulong ProvenanceGeneration;
        internal UploadBatch(ID3D12Device device, ulong capacity)
        {
            Upload = device.CreateCommittedResource(HeapType.Upload, ResourceDescription.Buffer(capacity), ResourceStates.GenericRead);
            try
            {
                Allocator = device.CreateCommandAllocator(CommandListType.Copy);
                try
                {
                    Commands = device.CreateCommandList<ID3D12GraphicsCommandList>(CommandListType.Copy, Allocator);
                    try { Commands.Close(); }
                    catch { Commands.Dispose(); throw; }
                }
                catch { Allocator.Dispose(); throw; }
            }
            catch { Upload.Dispose(); throw; }
            Capacity = capacity;
        }
        public void Dispose() { Commands.Dispose(); Allocator.Dispose(); Upload.Dispose(); }
    }
}
