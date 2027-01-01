using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ForgeLine.Core;

namespace ForgeLine.Ecs;

public sealed class EntityRegistry
{
    private readonly EntityAllocator _entities;
    private readonly Dictionary<Type, IComponentStore> _componentStores = new();
    private (string Name, IComponentStore Store)[] _storesByName = [];
    // The same stores by component number. Every component access goes through here, so it must not hash a type.
    private IComponentStore?[] _storesByNumber = [];
    private ulong _structuralVersion;
    private EntityRegistry? _origin;

    public EntityRegistry(int initialEntityCapacity = 256)
    {
        _entities = new EntityAllocator(initialEntityCapacity);
    }

    public int EntityCount => _entities.Count;

    public int Capacity => _entities.Capacity;

    public int ComponentTypeCount => _componentStores.Count;

    public EntityRegistryDiagnostics Diagnostics =>
        new(
            EntityCount,
            Capacity,
            ComponentTypeCount,
            GetTotalComponentCount());

    /// <summary>The registry this one was last copied from, otherwise this registry. Copies of one registry share it.</summary>
    public EntityRegistry Origin => _origin ?? this;

    internal ulong StructuralVersion => _structuralVersion;

    public EntityId CreateEntity()
    {
        EntityId entity = _entities.Create();
        _structuralVersion++;
        return entity;
    }

    public bool DestroyEntity(EntityId entity)
    {
        if (!_entities.IsAlive(entity))
        {
            return false;
        }

        foreach (IComponentStore store in _componentStores.Values)
        {
            store.Remove(entity);
        }

        bool destroyed = _entities.Destroy(entity);
        _structuralVersion++;
        return destroyed;
    }

    public bool IsAlive(EntityId entity)
    {
        return _entities.IsAlive(entity);
    }

    public void AddComponent<T>(EntityId entity, in T component)
        where T : struct
    {
        EnsureAlive(entity);

        ComponentStore<T> store = GetOrCreateStore<T>();
        store.Add(entity, component);
        _structuralVersion++;
    }

    public bool RemoveComponent<T>(EntityId entity)
        where T : struct
    {
        EnsureAlive(entity);

        if (!TryGetStore<T>(out ComponentStore<T>? store) || !store.Remove(entity))
        {
            return false;
        }

        _structuralVersion++;
        return true;
    }

    public bool HasComponent<T>(EntityId entity)
        where T : struct
    {
        return _entities.IsAlive(entity)
            && TryGetStore<T>(out ComponentStore<T>? store)
            && store.Contains(entity);
    }

    public bool TryGetComponent<T>(EntityId entity, out T component)
        where T : struct
    {
        if (!_entities.IsAlive(entity)
            || !TryGetStore<T>(out ComponentStore<T>? store)
            || !store.TryGet(entity, out component))
        {
            component = default;
            return false;
        }

        return true;
    }

    public ref T GetComponent<T>(EntityId entity)
        where T : struct
    {
        EnsureAlive(entity);

        if (!TryGetStore<T>(out ComponentStore<T>? store))
        {
            throw new KeyNotFoundException($"No component store is registered for {typeof(T).Name}.");
        }

        return ref store.GetRef(entity);
    }

    public void SetComponent<T>(EntityId entity, in T component)
        where T : struct
    {
        EnsureAlive(entity);

        if (!TryGetStore<T>(out ComponentStore<T>? store))
        {
            throw new KeyNotFoundException($"No component store is registered for {typeof(T).Name}.");
        }

        store.Set(entity, component);
    }

    public int GetComponentCount<T>()
        where T : struct
    {
        return TryGetStore<T>(out ComponentStore<T>? store) ? store.Count : 0;
    }

    public ComponentCount[] GetComponentCounts()
    {
        // Kinds of components are never taken away, and their order is the same every time.
        if (_storesByName.Length != _componentStores.Count)
        {
            _storesByName = [.. _componentStores.Values.Select(static store => (store.ComponentType.FullName ?? store.ComponentType.Name, store))
                .OrderBy(static entry => entry.Item1, StringComparer.Ordinal)];
        }

        (string Name, IComponentStore Store)[] stores = _storesByName;
        var counts = new ComponentCount[stores.Length];
        for (int index = 0; index < counts.Length; index++) counts[index] = new(stores[index].Name, stores[index].Store.Count);
        return counts;
    }

    public EntityRegistrySnapshot CaptureSnapshot()
    {
        var aliveEntities =
            new List<EntityId>(
                _entities.Count);

        for (int index = 0;
             index < _entities.SlotCount;
             index++)
        {
            if (_entities.TryGetAliveEntity(
                    index,
                    out EntityId entity))
            {
                aliveEntities.Add(entity);
            }
        }

        var options =
            new JsonSerializerOptions
            {
                IncludeFields = true,
                NumberHandling =
                    JsonNumberHandling
                        .AllowNamedFloatingPointLiterals
            };
        IComponentStore[] stores =
            _componentStores.Values.ToArray();

        Array.Sort(
            stores,
            static (left, right) =>
                StringComparer.Ordinal.Compare(
                    left.ComponentType.FullName ??
                    left.ComponentType.Name,
                    right.ComponentType.FullName ??
                    right.ComponentType.Name));

        var snapshots =
            new List<ComponentStoreSnapshot>(
                stores.Length);

        for (int storeIndex = 0;
             storeIndex < stores.Length;
             storeIndex++)
        {
            IComponentStore store =
                stores[storeIndex];
            var components =
                new ComponentStateSnapshot[
                    store.Count];

            for (int componentIndex = 0;
                 componentIndex < store.Count;
                 componentIndex++)
            {
                EntityId entity =
                    store.GetEntityAt(
                        componentIndex);
                object component =
                    store.GetBoxedComponentAt(
                        componentIndex);
                string json =
                    JsonSerializer.Serialize(
                        component,
                        store.ComponentType,
                        options);

                components[componentIndex] =
                    new ComponentStateSnapshot(
                        entity,
                        json);
            }

            Array.Sort(
                components,
                static (left, right) =>
                    left.Entity.CompareTo(
                        right.Entity));

            snapshots.Add(
                new ComponentStoreSnapshot(
                    store.ComponentType.FullName ??
                    store.ComponentType.Name,
                    components));
        }

        return new EntityRegistrySnapshot(
            EntityCount,
            Capacity,
            _structuralVersion,
            aliveEntities,
            snapshots);
    }

    /// <summary>
    /// Makes <paramref name="target"/> an independent copy of this registry that another thread may read while this
    /// one changes. A target that is used again keeps its arrays and only takes over what can have changed.
    /// Objects behind references are shared, so components must only refer to immutable ones.
    /// </summary>
    public void CopyTo(EntityRegistry target)
    {
        PrepareCopyTo(target);
        CopyComponentsTo(target, 0, 1);
    }

    /// <summary>
    /// First half of <see cref="CopyTo"/>. Afterwards every part of <see cref="CopyComponentsTo"/> has to run before the
    /// copy may be read. The parts may run at the same time, as long as nobody changes this registry.
    /// </summary>
    public void PrepareCopyTo(EntityRegistry target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (ReferenceEquals(target, this))
        {
            throw new ArgumentException("A registry cannot be copied into itself.", nameof(target));
        }

        bool sameOrigin = ReferenceEquals(target._origin, this);
        if (!sameOrigin && target.Origin == target && target.ComponentTypeCount + target._entities.SlotCount > 0)
        {
            throw new ArgumentException("The target of a copy must be empty or an earlier copy.", nameof(target));
        }

        if (!sameOrigin)
        {
            target._componentStores.Clear();
            target._storesByName = [];
            target._storesByNumber = [];
            target._origin = this;
        }

        if (!sameOrigin || target._structuralVersion != _structuralVersion)
        {
            _entities.CopyTo(target._entities);
            target._structuralVersion = _structuralVersion;
        }

        if (target._storesByNumber.Length != _storesByNumber.Length)
        {
            Array.Resize(ref target._storesByNumber, _storesByNumber.Length);
        }

        for (int number = 0; number < _storesByNumber.Length; number++)
        {
            if (_storesByNumber[number] is not { } store)
            {
                continue;
            }

            if (target._storesByNumber[number] is not { } copy)
            {
                copy = store.CreateEmpty();
                target._storesByNumber[number] = copy;
                target._componentStores.Add(copy.ComponentType, copy);
            }
        }
    }

    /// <summary>Copies the components of one of <paramref name="parts"/> parts to a prepared target.</summary>
    public void CopyComponentsTo(EntityRegistry target, int part, int parts)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parts);
        ArgumentOutOfRangeException.ThrowIfNegative(part);
        for (int number = part; number < _storesByNumber.Length; number += parts)
        {
            if (_storesByNumber[number] is { } store) store.CopyTo(target._storesByNumber[number]!);
        }
    }

    public EntityQuery<T> Query<T>(QueryIterationOrder order = QueryIterationOrder.Dense)
        where T : struct
    {
        TryGetStore<T>(out ComponentStore<T>? store);
        return new EntityQuery<T>(this, store, order);
    }

    public EntityQuery<TFirst, TSecond> Query<TFirst, TSecond>(
        QueryIterationOrder order = QueryIterationOrder.Dense)
        where TFirst : struct
        where TSecond : struct
    {
        TryGetStore<TFirst>(out ComponentStore<TFirst>? first);
        TryGetStore<TSecond>(out ComponentStore<TSecond>? second);
        return new EntityQuery<TFirst, TSecond>(this, first, second, order);
    }

    private int GetTotalComponentCount()
    {
        int total = 0;

        foreach (IComponentStore store in _componentStores.Values)
        {
            total = checked(total + store.Count);
        }

        return total;
    }

    private ComponentStore<T> GetOrCreateStore<T>()
        where T : struct
    {
        if (TryGetStore<T>(out ComponentStore<T>? existing))
        {
            return existing;
        }

        var store = new ComponentStore<T>(Capacity);
        _componentStores.Add(typeof(T), store);
        int number = ComponentNumber<T>.Value;
        if (number >= _storesByNumber.Length)
        {
            Array.Resize(ref _storesByNumber, Math.Max(number + 1, _storesByNumber.Length * 2));
        }

        _storesByNumber[number] = store;
        return store;
    }

    private bool TryGetStore<T>([NotNullWhen(true)] out ComponentStore<T>? store)
        where T : struct
    {
        IComponentStore?[] stores = _storesByNumber;
        int number = ComponentNumber<T>.Value;
        store = (uint)number < (uint)stores.Length
            ? Unsafe.As<ComponentStore<T>>(stores[number])
            : null;
        return store is not null;
    }

    private void EnsureAlive(EntityId entity)
    {
        if (_entities.IsAlive(entity))
        {
            return;
        }

        EngineInvariant.Fail(
            DiagnosticCategory.Ecs,
            "ECS_ENTITY_NOT_ALIVE",
            $"Entity {entity} is not alive.");
    }
}

/// <summary>Numbers component types in the order of their first use in this process. Never saved and never ordered by.</summary>
internal static class ComponentNumber
{
    private static int _next = -1;

    internal static int Next() => Interlocked.Increment(ref _next);
}

internal static class ComponentNumber<T>
    where T : struct
{
    internal static readonly int Value = ComponentNumber.Next();
}
