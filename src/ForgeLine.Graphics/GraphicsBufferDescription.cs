namespace ForgeLine.Graphics;

public enum GraphicsBufferMemory
{
    GpuLocal,
    Upload,
    /// <summary>The graphics card writes it by copy, the processor reads it after the frame is complete.</summary>
    Readback
}

public readonly record struct GraphicsBufferDescription(
    ulong SizeInBytes,
    GraphicsBufferMemory Memory = GraphicsBufferMemory.GpuLocal)
{
    /// <summary>Compute passes, clears and copies can write this buffer.</summary>
    public bool Writable { get; init; }

    internal void Validate()
    {
        if (SizeInBytes == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SizeInBytes),
                SizeInBytes,
                "Graphics buffers must contain at least one byte.");
        }

        if (!Writable) return;
        if (Memory != GraphicsBufferMemory.GpuLocal)
            throw new ArgumentException("Only buffers in graphics memory can be written by the graphics card.", nameof(Writable));
        if (SizeInBytes % 4 != 0)
            throw new ArgumentOutOfRangeException(nameof(SizeInBytes), SizeInBytes, "Writable buffers must have a multiple of four bytes.");
    }
}
