using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.WorldTables;

/// <summary>Memory for the changes of one frame. It is used again when the graphics card has finished that frame.</summary>
internal sealed class UploadArena(IGraphicsDevice graphics) : IDisposable
{
    private const int SmallestBlock = 64 * 1024;
    private readonly Dictionary<int, Frame> _frames = [];
    private Frame? _current;

    /// <summary>Everything handed out since this arena exists.</summary>
    internal long WrittenBytes { get; private set; }
    internal long RetainedBytes { get; private set; }

    /// <summary>Several views of one frame call this. Only the first call gives the memory free.</summary>
    internal void Begin(int frameIndex)
    {
        if (!_frames.TryGetValue(frameIndex, out _current)) _frames.Add(frameIndex, _current = new());
        ulong presented = graphics.PresentedFrameCount;
        if (_current.Presented == presented) return;
        _current.Presented = presented;
        _current.Used = 0;
        int needed = _current.Written;
        _current.Written = 0;
        // Many small blocks become one that is large enough for all of them.
        if (_current.Blocks.Count < 2)
        {
            if (_current.Blocks.Count == 1) _current.Memory = Map(_current.Blocks[0]);
            return;
        }
        foreach (IGraphicsBuffer block in _current.Blocks) Release(block);
        _current.Blocks.Clear();
        AddBlock(_current, needed);
    }

    internal (IGraphicsBuffer Buffer, int Offset) Write<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data);
        Frame frame = _current!;
        // Without direct access a block belongs to the first command that reads it.
        if (frame.Blocks.Count == 0 || (ulong)(frame.Used + bytes.Length) > frame.Blocks[^1].Description.SizeInBytes ||
            frame.Memory.IsEmpty && frame.Used > 0)
            AddBlock(frame, bytes.Length);
        IGraphicsBuffer buffer = frame.Blocks[^1];
        int offset = frame.Used;
        if (frame.Memory.IsEmpty) buffer.SetData(bytes, offset); else bytes.CopyTo(frame.Memory.Span[offset..]);
        frame.Used = offset + bytes.Length + 15 & ~15;
        frame.Written = checked(frame.Written + frame.Used - offset);
        WrittenBytes += bytes.Length;
        return (buffer, offset);
    }

    private void AddBlock(Frame frame, int bytes)
    {
        int size = SmallestBlock;
        while (size < bytes) size = checked(size * 2);
        frame.Blocks.Add(graphics.CreateBuffer(new((ulong)size, GraphicsBufferMemory.Upload)));
        frame.Used = 0;
        frame.Memory = Map(frame.Blocks[^1]);
        RetainedBytes += size;
    }

    private static Memory<byte> Map(IGraphicsBuffer block) => block.MapForWriting(checked((int)block.Description.SizeInBytes));

    private void Release(IGraphicsBuffer block) { RetainedBytes -= (long)block.Description.SizeInBytes; block.Dispose(); }

    public void Dispose()
    {
        foreach (Frame frame in _frames.Values) foreach (IGraphicsBuffer block in frame.Blocks) Release(block);
        _frames.Clear();
        _current = null;
    }

    private sealed class Frame
    {
        internal readonly List<IGraphicsBuffer> Blocks = [];
        internal ulong Presented = ulong.MaxValue;
        internal int Used, Written;
        internal Memory<byte> Memory;
    }
}
