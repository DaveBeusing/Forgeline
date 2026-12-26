using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice : IGraphicsFrameObservation
{
    private const int CompletedPassTimingCapacity = 16;
    private readonly GraphicsPassTimings[] _completedPassTimings = new GraphicsPassTimings[CompletedPassTimingCapacity];
    private int _nextCompletedPassTiming;
    private PassTimestampLayout? _passTimestamps;
    private ID3D12QueryHeap? _passQueries;
    private ID3D12Resource? _passReadback;
    private GraphicsPassTimings _latestPassTimings;
    private long _pipelinesCreated, _buffersCreated, _pipelineCreationTicks;

    public ulong LastSubmittedFence { get { ThrowIfDisposed(); return _lastSubmittedFrameFence; } }

    public GraphicsWorkTotals WorkTotals
    {
        get
        {
            ThrowIfDisposed();
            return new(_pipelinesCreated, System.Diagnostics.Stopwatch.GetElapsedTime(0, _pipelineCreationTicks).TotalMilliseconds,
                _buffersCreated, _textureUploadCount, DxcShaderCompiler.CompiledCount);
        }
    }

    public bool TryGetPassTimings(ulong submissionFence, out GraphicsPassTimings timings)
    {
        ThrowIfDisposed();
        if (submissionFence != 0)
            foreach (ref readonly GraphicsPassTimings completed in _completedPassTimings.AsSpan())
                if (completed.SubmissionFence == submissionFence) { timings = completed; return true; }
        timings = default;
        return false;
    }

    public GraphicsMemoryDiagnostics SampleMemoryBudget() { ThrowIfDisposed(); return CaptureMemoryBudget(); }

    private void InitializePassTimings(int frameCount)
    {
        _passTimestamps = new(frameCount);
        uint slots = checked((uint)(frameCount * PassTimestampLayout.SlotsPerFrame));
        _passQueries = _device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, slots));
        _passReadback = _device.CreateCommittedResource(HeapType.Readback,
            ResourceDescription.Buffer(checked((ulong)slots * sizeof(ulong))), ResourceStates.CopyDest);
        _passReadback.Name = "ForgeLine Pass Timestamp Readback";
    }

    internal void MarkTiming(GraphicsTimingPass pass)
    {
        ValidateRecording();
        if (_passTimestamps is null) return;
        int slot = _passTimestamps.Mark(_frameIndex, pass);
        if (slot >= 0) _commandList.EndQuery(_passQueries!, QueryType.Timestamp, checked((uint)slot));
    }

    private void BeginPassTimings(int frame)
    {
        if (_passTimestamps is null) return;
        _passTimestamps.Begin(frame);
        MarkTiming(GraphicsTimingPass.Other);
    }

    private void EndPassTimings(int frame)
    {
        if (_passTimestamps is null) return;
        _commandList.EndQuery(_passQueries!, QueryType.Timestamp, checked((uint)_passTimestamps.Close(frame)));
        uint first = checked((uint)PassTimestampLayout.FirstSlot(frame));
        _commandList.ResolveQueryData(_passQueries!, QueryType.Timestamp, first, checked((uint)_passTimestamps.UsedSlots(frame)),
            _passReadback!, checked((ulong)first * sizeof(ulong)));
    }

    private void ReadCompletedPassTimings(int frame)
    {
        if (_passTimestamps is null || !_passTimestamps.IsClosed(frame)) return;
        Span<ulong> ticks = stackalloc ulong[PassTimestampLayout.SlotsPerFrame];
        ticks = ticks[.._passTimestamps.UsedSlots(frame)];
        int offset = PassTimestampLayout.FirstSlot(frame) * sizeof(ulong);
        for (int i = 0; i < ticks.Length; i++) ticks[i] = _passReadback!.GetData<ulong>(offset + i * sizeof(ulong));
        if (_passTimestamps.TryResolve(frame, ticks, _timestampFrequency, _frameFenceValues[frame], out var timings))
        {
            _completedPassTimings[_nextCompletedPassTiming] = timings;
            _nextCompletedPassTiming = (_nextCompletedPassTiming + 1) % CompletedPassTimingCapacity;
            if (timings.SubmissionFence > _latestPassTimings.SubmissionFence) _latestPassTimings = timings;
        }
        _passTimestamps.Discard(frame);
    }

    private void ResetPassTimings()
    {
        _latestPassTimings = default;
        if (_passTimestamps is null) return;
        for (int frame = 0; frame < _passTimestamps.FrameCount; frame++) _passTimestamps.Discard(frame);
    }

    private void ReleasePassTimings()
    {
        _passReadback?.Dispose(); _passQueries?.Dispose();
        _passReadback = null; _passQueries = null; _passTimestamps = null;
    }
}
