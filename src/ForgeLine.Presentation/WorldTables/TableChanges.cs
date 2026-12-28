using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation.WorldTables;

/// <summary>Collects changes of one size and lets a compute pass put them into a table.</summary>
internal sealed class TableChanges(IGraphicsDevice graphics) : IDisposable
{
    private readonly PooledSubmissionList<uint> _message = new();
    private IGraphicsComputePipeline? _pipeline;

    internal void Begin() => _message.Clear();

    /// <param name="address">Where the first word goes, in bytes from the start of the table.</param>
    internal void Add(uint address, ReadOnlySpan<uint> words)
    {
        _message.Add(address);
        foreach (uint word in words) _message.Add(word);
    }

    /// <param name="words">Size of every change since <see cref="Begin"/>.</param>
    internal void Apply(IGraphicsCommandContext context, UploadArena arena, IGraphicsBuffer table, int words)
    {
        if (_message.Count == 0) return;
        int count = _message.Count / (words + 1);
        (IGraphicsBuffer source, int offset) = arena.Write(_message.Items);
        context.SetComputePipeline(_pipeline ??= WorldTableShaders.CreateChanges(graphics));
        context.SetComputeConstants([(uint)count, (uint)words]);
        context.SetComputeBuffer(0, source, offset);
        context.SetComputeWritableBuffer(0, table);
        context.Dispatch(WorldTableViews.Groups(count));
    }

    /// <summary>Replaces a table that has become too small and keeps its content.</summary>
    internal void Grow(IGraphicsCommandContext context, ref IGraphicsBuffer? buffer, int records, int recordBytes)
    {
        ulong needed = checked((ulong)Math.Max(records, 1) * (ulong)recordBytes);
        if (buffer is not null && buffer.Description.SizeInBytes >= needed) return;
        IGraphicsBuffer replacement = graphics.CreateBuffer(new(needed) { Writable = true });
        if (buffer is not null)
        {
            context.CopyBuffer(buffer, replacement, checked((int)buffer.Description.SizeInBytes));
            buffer.Dispose();
        }
        buffer = replacement;
    }

    internal void Release() => _message.Release();

    public void Dispose() { _message.Release(); _pipeline?.Dispose(); _pipeline = null; }
}

/// <summary>A table that the processor changes and the graphics card reads. Only records that differ are sent.</summary>
internal sealed class MirroredTable<T> : IDisposable where T : unmanaged, IEquatable<T>
{
    private const int SmallestTable = 64;
    private static readonly int Words = Marshal.SizeOf<T>() / sizeof(uint);
    private T[] _items = [];
    private bool[] _marked = [];
    private readonly List<int> _changed = [];

    internal IGraphicsBuffer? Buffer { get; private set; }
    internal long GraphicsBytes => (long)(Buffer?.Description.SizeInBytes ?? 0);
    internal int Capacity => _items.Length;
    internal ReadOnlySpan<T> Items => _items;
    internal ref readonly T this[int index] => ref _items[index];

    internal void Set(int index, in T value)
    {
        if (index >= _items.Length)
        {
            int capacity = Math.Max(SmallestTable, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)index + 1));
            Array.Resize(ref _items, capacity); Array.Resize(ref _marked, capacity);
        }
        if (_items[index].Equals(value)) return;
        _items[index] = value;
        if (_marked[index]) return;
        _marked[index] = true;
        _changed.Add(index);
    }

    internal void Upload(IGraphicsCommandContext context, UploadArena arena, TableChanges changes)
    {
        IGraphicsBuffer? buffer = Buffer;
        changes.Grow(context, ref buffer, _items.Length, Words * sizeof(uint));
        Buffer = buffer;
        if (_changed.Count == 0) return;
        changes.Begin();
        foreach (int index in _changed)
        {
            _marked[index] = false;
            changes.Add((uint)(index * Words * sizeof(uint)), MemoryMarshal.Cast<T, uint>(_items.AsSpan(index, 1)));
        }
        changes.Apply(context, arena, Buffer!, Words);
        _changed.Clear();
    }

    /// <summary>Forgets everything, also in graphics memory.</summary>
    internal void Reset()
    {
        Buffer?.Dispose();
        Buffer = null;
        _items = []; _marked = []; _changed.Clear();
    }

    public void Dispose() => Reset();
}
