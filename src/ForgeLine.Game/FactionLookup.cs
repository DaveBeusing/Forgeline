using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>
/// Tells the side of an entity without copying its components. Systems that look at everything around each unit fill
/// it once per tick. It only knows entities that lived then, and their sides must not change until it is filled again.
/// </summary>
internal sealed class FactionLookup
{
    private (uint Generation, uint Faction)[] _sides = [];
    private int _used;

    public void Collect<T>(EntityRegistry entities, Func<T, FactionId> factionOf) where T : struct
    {
        Array.Clear(_sides, 0, _used);
        _used = 0;
        foreach (EntityId entity in entities.Query<T>())
        {
            int index = (int)entity.Index;
            if (index >= _sides.Length) Array.Resize(ref _sides, Math.Max(index + 1, _sides.Length * 2));
            _sides[index] = (entity.Generation, factionOf(entities.GetComponent<T>(entity)).Value);
            _used = Math.Max(_used, index + 1);
        }
    }

    public bool IsOf(EntityId entity, FactionId faction)
    {
        (uint Generation, uint Faction)[] sides = _sides;
        if (entity.Index >= (uint)sides.Length || entity.Generation == 0) return false;
        ref readonly var side = ref sides[(int)entity.Index];
        return side.Generation == entity.Generation && side.Faction == faction.Value;
    }

    /// <summary>Whether the entity has a side at all, and another one than this.</summary>
    public bool IsEnemyOf(EntityId entity, FactionId faction)
    {
        (uint Generation, uint Faction)[] sides = _sides;
        if (entity.Index >= (uint)sides.Length || entity.Generation == 0) return false;
        ref readonly var side = ref sides[(int)entity.Index];
        return side.Generation == entity.Generation && side.Faction != faction.Value;
    }
}
