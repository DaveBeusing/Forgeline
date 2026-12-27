using ForgeLine.Core;

namespace ForgeLine.Ecs;

internal interface IComponentStore
{
    Type ComponentType { get; }

    int Count { get; }

    bool Remove(EntityId entity);

    EntityId GetEntityAt(int denseIndex);

    object GetBoxedComponentAt(int denseIndex);

    IComponentStore CreateEmpty();

    /// <summary>Makes <paramref name="target"/>, a store of the same component type, equal to this one.</summary>
    void CopyTo(IComponentStore target);
}
