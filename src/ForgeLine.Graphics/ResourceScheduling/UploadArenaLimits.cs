namespace ForgeLine.Graphics;

internal static class UploadArenaLimits
{
    /// <summary>The slot after the normal ones takes single transfers that are larger.</summary>
    internal const int NormalSlots = 3, SlotCount = NormalSlots + 1;
    internal const ulong NormalBytes = 4 * 1024 * 1024;
    internal const ulong MaximumTransferBytes = 128 * 1024 * 1024;
    internal const ulong MaximumResidentBytes = NormalSlots * NormalBytes + MaximumTransferBytes;
    internal const int MaximumTransfersPerBatch = 256;
    /// <summary>What optional loading may upload in one frame.</summary>
    internal const long FrameBytes = 4 * 1024 * 1024;
    /// <summary>One millisecond. Many small meshes take longer to create than to copy.</summary>
    internal static readonly long FrameTicks = System.Diagnostics.Stopwatch.Frequency / 1_000;

    internal static ulong Align(ulong bytes) => checked((bytes + 511) & ~511UL);
    internal static ulong Capacity(ulong bytes)
    {
        if (bytes == 0 || bytes > MaximumTransferBytes)
            throw new ArgumentOutOfRangeException(nameof(bytes), "Upload transfer must be between one byte and 128 MiB.");
        return checked((bytes + NormalBytes - 1) / NormalBytes * NormalBytes);
    }
    internal static bool CanAppend(ulong used, ulong capacity, ulong bytes, int transfers) =>
        transfers < MaximumTransfersPerBatch && Align(used) <= capacity && bytes <= capacity - Align(used);
    internal static bool CanReset(ulong submitted, ulong completed) =>
        submitted != ulong.MaxValue && submitted <= completed;
}

internal enum SchedulingOperation { AllocateUpload, MapUpload, AllocateDescriptor, CloseUpload, ExecuteUpload, SignalUpload, ExecuteFrame, SignalFrame, Present, Resize, Dispose }

internal readonly record struct UploadArenaDiagnostics(
    int Slots, ulong ResidentBytes, ulong PeakResidentBytes, long Allocations,
    long Transfers, long Submissions, long BackpressureWaits, long UploadedBytes,
    double? MemorySampleAgeMilliseconds)
{
    /// <summary>How often a frame needed something whose copy was still running.</summary>
    public long QueueWaits { get; init; }
}
