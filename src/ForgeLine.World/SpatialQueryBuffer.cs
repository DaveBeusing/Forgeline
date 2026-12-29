using System.Runtime.InteropServices;
using ForgeLine.Core;

namespace ForgeLine.World;

public sealed class SpatialQueryBuffer
{
    private readonly List<EntityId> _entities;

    public SpatialQueryBuffer(int initialCapacity = 64)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        _entities = new List<EntityId>(initialCapacity);
    }

    /// <summary>Room for the blocks of the running query. It belongs to the buffer, so queries can run side by side.</summary>
    internal SpatialGridIndex.SpatialBlock?[] Blocks { get; set; } = [];

    public int Count => _entities.Count;

    public ReadOnlySpan<EntityId> Results =>
        CollectionsMarshal.AsSpan(_entities);

    public void Clear()
    {
        _entities.Clear();
    }

    internal void Add(EntityId entity)
    {
        _entities.Add(entity);
    }

    internal void SortStable()
    {
        _entities.Sort();
    }
}
