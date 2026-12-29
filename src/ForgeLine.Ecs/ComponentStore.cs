using System.Runtime.CompilerServices;
using ForgeLine.Core;

namespace ForgeLine.Ecs;

internal sealed class ComponentStore<T> : IComponentStore
    where T : struct
{
    private int[] _sparse;
    private EntityId[] _entities;
    private T[] _components;
    private int _count;
    // One bit for each entity index that has the component. Queries in entity order walk these instead of every index.
    private ulong[] _members;
    // Rises when an entity gains or loses the component. Values change without it. The journal holds the places in
    // the two index arrays that the last changes touched, so an earlier copy need not take over whole arrays.
    private const int JournalLength = 256;
    private ulong _layoutVersion;
    private (int Sparse, int Dense)[]? _journal;
    private ComponentStore<T>? _copiedFrom;
    private ulong _copiedLayoutVersion;

    public ComponentStore(int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        int capacity = Math.Max(1, initialCapacity);
        _sparse = new int[capacity];
        _entities = new EntityId[capacity];
        _components = new T[capacity];
        _members = new ulong[WordsFor(capacity)];
    }

    public Type ComponentType => typeof(T);

    public int Count => _count;

    /// <summary>Bit <c>n</c> of word <c>w</c> tells whether the entity with index <c>64 w + n</c> has the component.</summary>
    internal ReadOnlySpan<ulong> Members => _members;

    /// <summary>The entity of an index that is among <see cref="Members"/>.</summary>
    internal EntityId GetMember(int entityIndex) => _entities[_sparse[entityIndex] - 1];

    public bool Contains(EntityId entity)
    {
        return TryGetDenseIndex(entity, out _);
    }

    public void Add(EntityId entity, in T component)
    {
        EnsureSparseCapacity(entity.Index);

        if (TryGetDenseIndex(entity, out _))
        {
            throw new InvalidOperationException($"Entity {entity} already has component {typeof(T).Name}.");
        }

        EnsureDenseCapacity(_count + 1);

        int denseIndex = _count;
        _entities[denseIndex] = entity;
        _components[denseIndex] = component;
        _sparse[(int)entity.Index] = denseIndex + 1;
        _members[entity.Index >> 6] |= 1UL << (int)(entity.Index & 63);
        _count++;
        Touch((int)entity.Index, denseIndex);
    }

    public bool Remove(EntityId entity)
    {
        if (!TryGetDenseIndex(entity, out int denseIndex))
        {
            return false;
        }

        int lastIndex = _count - 1;
        _sparse[(int)entity.Index] = 0;
        _members[entity.Index >> 6] &= ~(1UL << (int)(entity.Index & 63));

        if (denseIndex != lastIndex)
        {
            EntityId movedEntity = _entities[lastIndex];
            _entities[denseIndex] = movedEntity;
            _components[denseIndex] = _components[lastIndex];
            _sparse[(int)movedEntity.Index] = denseIndex + 1;
            Touch((int)movedEntity.Index, denseIndex);
        }

        _entities[lastIndex] = default;
        _components[lastIndex] = default;
        _count--;
        Touch((int)entity.Index, lastIndex);

        return true;
    }

    public bool TryGet(EntityId entity, out T component)
    {
        if (!TryGetDenseIndex(entity, out int denseIndex))
        {
            component = default;
            return false;
        }

        component = _components[denseIndex];
        return true;
    }

    public ref T GetRef(EntityId entity)
    {
        if (!TryGetDenseIndex(entity, out int denseIndex))
        {
            throw new KeyNotFoundException($"Entity {entity} does not have component {typeof(T).Name}.");
        }

        return ref _components[denseIndex];
    }

    public void Set(EntityId entity, in T component)
    {
        if (!TryGetDenseIndex(entity, out int denseIndex))
        {
            throw new KeyNotFoundException($"Entity {entity} does not have component {typeof(T).Name}.");
        }

        _components[denseIndex] = component;
    }

    public EntityId GetEntityAt(int denseIndex)
    {
        if ((uint)denseIndex >= (uint)_count)
        {
            throw new ArgumentOutOfRangeException(nameof(denseIndex));
        }

        return _entities[denseIndex];
    }

    public object GetBoxedComponentAt(int denseIndex)
    {
        if ((uint)denseIndex >= (uint)_count)
        {
            throw new ArgumentOutOfRangeException(nameof(denseIndex));
        }

        return _components[denseIndex];
    }

    public IComponentStore CreateEmpty() => new ComponentStore<T>(1);

    public void CopyTo(IComponentStore target)
    {
        var copy = (ComponentStore<T>)target;
        if (copy._components.Length < _count)
        {
            copy._components = new T[_components.Length];
        }

        if (!ReferenceEquals(copy._copiedFrom, this) || copy._copiedLayoutVersion != _layoutVersion)
        {
            CopyLayoutTo(copy);
        }

        Array.Copy(_components, copy._components, _count);
    }

    private void CopyLayoutTo(ComponentStore<T> copy)
    {
        ulong missed = _layoutVersion - copy._copiedLayoutVersion;
        if (_journal is not null && ReferenceEquals(copy._copiedFrom, this) && missed <= JournalLength &&
            copy._entities.Length == _entities.Length && copy._sparse.Length == _sparse.Length)
        {
            for (ulong version = copy._copiedLayoutVersion; version != _layoutVersion; version++)
            {
                (int sparse, int dense) = _journal[version % JournalLength];
                copy._sparse[sparse] = _sparse[sparse];
                copy._members[sparse >> 6] = _members[sparse >> 6];
                copy._entities[dense] = _entities[dense];
            }
        }
        else
        {
            if (copy._entities.Length != _entities.Length)
            {
                copy._entities = new EntityId[_entities.Length];
            }

            if (copy._sparse.Length != _sparse.Length)
            {
                copy._sparse = new int[_sparse.Length];
                copy._members = new ulong[_members.Length];
            }

            Array.Copy(_sparse, copy._sparse, _sparse.Length);
            Array.Copy(_members, copy._members, _members.Length);
            Array.Copy(_entities, copy._entities, _entities.Length);
            // Only stores that are copied pay for a journal.
            _journal ??= new (int, int)[JournalLength];
        }

        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && copy._count > _count)
        {
            Array.Clear(copy._components, _count, copy._count - _count);
        }

        copy._count = _count;
        copy._copiedFrom = this;
        copy._copiedLayoutVersion = _layoutVersion;
    }

    private void Touch(int sparse, int dense)
    {
        if (_journal is not null)
        {
            _journal[_layoutVersion % JournalLength] = (sparse, dense);
        }

        _layoutVersion++;
    }

    private bool TryGetDenseIndex(EntityId entity, out int denseIndex)
    {
        if (entity.Generation == 0 || entity.Index >= (uint)_sparse.Length)
        {
            denseIndex = -1;
            return false;
        }

        int marker = _sparse[(int)entity.Index];
        if (marker == 0)
        {
            denseIndex = -1;
            return false;
        }

        denseIndex = marker - 1;
        return denseIndex < _count && _entities[denseIndex] == entity;
    }

    private void EnsureSparseCapacity(uint entityIndex)
    {
        if (entityIndex < (uint)_sparse.Length)
        {
            return;
        }

        int requiredCapacity = checked((int)entityIndex + 1);
        int newCapacity = _sparse.Length;

        while (newCapacity < requiredCapacity)
        {
            newCapacity = checked(newCapacity * 2);
        }

        Array.Resize(ref _sparse, newCapacity);
        Array.Resize(ref _members, WordsFor(newCapacity));
    }

    private static int WordsFor(int entityCount) => (entityCount + 63) >> 6;

    private void EnsureDenseCapacity(int requiredCapacity)
    {
        if (requiredCapacity <= _entities.Length)
        {
            return;
        }

        int newCapacity = _entities.Length;

        while (newCapacity < requiredCapacity)
        {
            newCapacity = checked(newCapacity * 2);
        }

        Array.Resize(ref _entities, newCapacity);
        Array.Resize(ref _components, newCapacity);
    }
}
