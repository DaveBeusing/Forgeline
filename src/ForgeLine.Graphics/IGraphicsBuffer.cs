namespace ForgeLine.Graphics;

public interface IGraphicsBuffer : IDisposable
{
    GraphicsBufferDescription Description { get; }

    void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0)
        where T : unmanaged;

    /// <summary>
    /// Returns the first bytes of an upload buffer for direct writing until the next frame is recorded, or nothing if
    /// the device wants <see cref="SetData{T}"/>. Several threads may write different parts. Never read this memory and
    /// write it in order, because it is not cached.
    /// </summary>
    Memory<byte> MapForWriting(int sizeInBytes) => default;

    /// <summary>Reads a <see cref="GraphicsBufferMemory.Readback"/> buffer. The frame that filled it must be complete.</summary>
    void GetData<T>(Span<T> data, int offsetInBytes = 0)
        where T : unmanaged =>
        throw new NotSupportedException("This graphics buffer cannot be read.");
}
