namespace ForgeLine.Graphics;

/// <summary>
/// Hands out places in equally large blocks of memory. It takes the smallest gap that fits and joins neighbouring
/// gaps again. It knows no graphics objects; the caller creates and releases the memory of a block.
/// </summary>
internal sealed class GraphicsMemoryBlocks(ulong blockBytes, Action<int> create, Action<int> release)
{
    private readonly List<Block?> _blocks = [];

    internal readonly record struct Place(int Block, ulong Offset, ulong Bytes, bool UsedBefore);

    internal ulong BlockBytes { get; } = blockBytes;
    internal int BlockCount { get; private set; }
    internal int PlaceCount { get; private set; }
    internal ulong UsedBytes { get; private set; }
    internal ulong TotalBytes => (ulong)BlockCount * BlockBytes;

    /// <param name="bytes">Size, a multiple of <paramref name="alignment"/>.</param>
    /// <param name="alignment">A power of two that divides the size of a block.</param>
    internal Place Take(ulong bytes, ulong alignment)
    {
        ArgumentOutOfRangeException.ThrowIfZero(bytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, BlockBytes);
        if (!ulong.IsPow2(alignment) || bytes % alignment != 0 || BlockBytes % alignment != 0)
            throw new ArgumentException("Sizes and blocks must be multiples of the alignment.", nameof(alignment));

        int block = -1, gap = -1;
        ulong smallest = ulong.MaxValue;
        for (int b = 0; b < _blocks.Count && smallest != bytes; b++)
        {
            if (_blocks[b] is not { } candidate) continue;
            for (int g = 0; g < candidate.Gaps.Count; g++)
            {
                (ulong start, ulong end) = candidate.Gaps[g];
                ulong aligned = Align(start, alignment);
                if (aligned + bytes > end || end - start >= smallest) continue;
                (block, gap, smallest) = (b, g, end - start);
            }
        }
        if (block < 0) (block, gap) = (AddBlock(), 0);

        Block owner = _blocks[block]!;
        (ulong from, ulong to) = owner.Gaps[gap];
        ulong offset = Align(from, alignment), after = offset + bytes;
        owner.Gaps.RemoveAt(gap);
        if (after < to) owner.Gaps.Insert(gap, (after, to));
        if (from < offset) owner.Gaps.Insert(gap, (from, offset));
        bool usedBefore = offset < owner.Touched;
        owner.Touched = Math.Max(owner.Touched, after);
        owner.Places++;
        PlaceCount++;
        UsedBytes += bytes;
        return new(block, offset, bytes, usedBefore);
    }

    internal void Return(Place place)
    {
        Block owner = _blocks[place.Block] ?? throw new InvalidOperationException("The block of this place is already released.");
        ulong start = place.Offset, end = place.Offset + place.Bytes;
        int next = owner.Gaps.FindIndex(gap => gap.Start >= end);
        if (next < 0) next = owner.Gaps.Count;
        if (next > 0 && owner.Gaps[next - 1].End > start) throw new InvalidOperationException("This place was already returned.");
        if (next < owner.Gaps.Count && owner.Gaps[next].Start == end)
        {
            end = owner.Gaps[next].End;
            owner.Gaps.RemoveAt(next);
        }
        if (next > 0 && owner.Gaps[next - 1].End == start)
        {
            start = owner.Gaps[--next].Start;
            owner.Gaps.RemoveAt(next);
        }
        owner.Gaps.Insert(next, (start, end));
        owner.Places--;
        PlaceCount--;
        UsedBytes -= place.Bytes;

        // One empty block stays, so that loading and unloading the same thing does not create memory again and again.
        if (owner.Places == 0 && _blocks.Exists(other => other is { Places: 0 } && other != owner)) RemoveBlock(place.Block);
    }

    /// <summary>Releases the memory of all blocks. No place may be used any more.</summary>
    internal void Clear()
    {
        for (int b = 0; b < _blocks.Count; b++)
            if (_blocks[b] is not null) RemoveBlock(b);
        PlaceCount = 0;
        UsedBytes = 0;
    }

    private int AddBlock()
    {
        int index = _blocks.IndexOf(null);
        if (index < 0)
        {
            index = _blocks.Count;
            _blocks.Add(null);
        }
        create(index);
        _blocks[index] = new Block(BlockBytes);
        BlockCount++;
        return index;
    }

    private void RemoveBlock(int index)
    {
        _blocks[index] = null;
        BlockCount--;
        release(index);
    }

    private static ulong Align(ulong value, ulong alignment) => (value + alignment - 1) & ~(alignment - 1);

    private sealed class Block(ulong bytes)
    {
        /// <summary>Free ranges in ascending order. Neighbours never touch.</summary>
        internal List<(ulong Start, ulong End)> Gaps { get; } = [(0, bytes)];
        internal int Places { get; set; }
        /// <summary>Memory beyond this offset still has the zeros of a new block.</summary>
        internal ulong Touched { get; set; }
    }
}
