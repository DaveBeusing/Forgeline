using System.Numerics;
using ForgeLine.Core;

namespace ForgeLine.Ecs;

public readonly struct EntityQuery<T>
    where T : struct
{
    private readonly EntityRegistry _registry;
    private readonly ComponentStore<T>? _store;
    private readonly QueryIterationOrder _order;

    internal EntityQuery(
        EntityRegistry registry,
        ComponentStore<T>? store,
        QueryIterationOrder order)
    {
        _registry = registry;
        _store = store;
        _order = order;
    }

    public Enumerator GetEnumerator()
    {
        return new Enumerator(_registry, _store, _order);
    }

    public struct Enumerator
    {
        private readonly EntityRegistry _registry;
        private readonly ComponentStore<T>? _store;
        private readonly QueryIterationOrder _order;
        private readonly ulong _structuralVersion;
        private int _position;
        private ulong _pending;
        private EntityId _current;

        internal Enumerator(
            EntityRegistry registry,
            ComponentStore<T>? store,
            QueryIterationOrder order)
        {
            _registry = registry;
            _store = store;
            _order = order;
            _structuralVersion = registry.StructuralVersion;
            _position = -1;
            _pending = 0;
            _current = default;
        }

        public readonly EntityId Current => _current;

        public bool MoveNext()
        {
            EnsureUnmodified();

            if (_store is null)
            {
                return false;
            }

            return _order == QueryIterationOrder.StableByEntityIndex
                ? MoveNextStable()
                : MoveNextDense();
        }

        private bool MoveNextDense()
        {
            int next = _position + 1;
            if (next >= _store!.Count)
            {
                return false;
            }

            _position = next;
            _current = _store.GetEntityAt(next);
            return true;
        }

        private bool MoveNextStable()
        {
            // Here the position counts words of 64 entity indices, and the pending bits are those still to come.
            ReadOnlySpan<ulong> members = _store!.Members;
            while (_pending == 0)
            {
                if (_position + 1 >= members.Length)
                {
                    return false;
                }

                _pending = members[++_position];
            }

            _current = _store.GetMember((_position << 6) + BitOperations.TrailingZeroCount(_pending));
            _pending &= _pending - 1;
            return true;
        }

        private readonly void EnsureUnmodified()
        {
            if (_registry.StructuralVersion != _structuralVersion)
            {
                throw new InvalidOperationException(
                    "Entity/component structure changed while a query was being enumerated.");
            }
        }
    }
}
