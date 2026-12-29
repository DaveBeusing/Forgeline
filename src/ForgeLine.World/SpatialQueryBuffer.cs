using System.Runtime.InteropServices;
using ForgeLine.Core;

namespace ForgeLine.World;

public sealed class SpatialQueryBuffer
{
    private readonly List<EntityId> _entities;
    private ulong[] _keys = [];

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

    /// <summary>Puts the results in the order of their identifiers.</summary>
    public void SortStable()
    {
        // Plain numbers in the order of the identifiers sort several times faster than the identifiers themselves.
        Span<EntityId> entities = CollectionsMarshal.AsSpan(_entities);
        if (_keys.Length < entities.Length)
        {
            _keys = new ulong[_entities.Capacity];
        }

        Span<ulong> keys = _keys.AsSpan(0, entities.Length);
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = (ulong)entities[index].Index << 32 | entities[index].Generation;
        }

        keys.Sort();
        for (int index = 0; index < keys.Length; index++)
        {
            entities[index] = new EntityId((uint)(keys[index] >> 32), (uint)keys[index]);
        }
    }
}
