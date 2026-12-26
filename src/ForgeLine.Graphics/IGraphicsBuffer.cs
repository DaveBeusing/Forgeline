namespace ForgeLine.Graphics;

public interface IGraphicsBuffer : IDisposable
{
    GraphicsBufferDescription Description { get; }

    void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0)
        where T : unmanaged;

    /// <summary>Reads a <see cref="GraphicsBufferMemory.Readback"/> buffer. The frame that filled it must be complete.</summary>
    void GetData<T>(Span<T> data, int offsetInBytes = 0)
        where T : unmanaged =>
        throw new NotSupportedException("This graphics buffer cannot be read.");
}
