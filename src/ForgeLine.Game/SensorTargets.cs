using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// What the sensors need to know about everything that can be found, collected once per tick. In a battle each sensor
/// looks at hundreds of units, and most of them are friends or were already found by a friend.
/// </summary>
internal sealed class SensorTargets
{
    private struct Target
    {
        public uint Generation, Faction;
        public Vector3 Position;
        /// <summary>The part of the range that is left because the target is hidden.</summary>
        public float HiddenFactor;
        public bool IsVisible, IsOnRadar, IsCamouflaged;
        /// <summary>Nobody but the owner sees a mine field before it is known.</summary>
        public Minefield? Mines;
        public PlayerId Owner;
    }

    private readonly Dictionary<FactionId, ulong[]> _identified = [];
    private Target[] _targets = [];
    private int _used;

    /// <summary>Notes everybody with a signature. What flies is left out, because sensors look for it on their own.</summary>
    public void Collect(EntityRegistry entities, SimulationTick tick, CamouflageMap? camouflage)
    {
        Array.Clear(_targets, 0, _used);
        _used = 0;
        bool anyConcealed = entities.GetComponentCount<Concealment>() != 0, anyMines = entities.GetComponentCount<Minefield>() != 0;
        foreach (EntityId entity in entities.Query<IntelligenceSignature, WorldTransform>())
        {
            int index = (int)entity.Index;
            if (index >= _targets.Length) Array.Resize(ref _targets, Math.Max(index + 1, _targets.Length * 2));
            _used = Math.Max(_used, index + 1);
            if (entities.TryGetComponent(entity, out AirMovementState air) && air.IsAirborne) continue;
            ref readonly IntelligenceSignature signature = ref entities.GetComponent<IntelligenceSignature>(entity);
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            _targets[index] = new Target
            {
                Generation = entity.Generation,
                Faction = signature.Faction.Value,
                Position = position,
                HiddenFactor = anyConcealed ? Concealment.FactorOf(entities, entity, tick) : 1,
                IsVisible = signature.VisualDetectable,
                IsOnRadar = signature.RadarDetectable,
                IsCamouflaged = camouflage is not null && camouflage.Hides(entities, entity, position)
            };
            if (anyMines && entities.TryGetComponent(entity, out Minefield mines) && entities.TryGetComponent(entity, out ControllableEntity control))
                (_targets[index].Mines, _targets[index].Owner) = (mines, control.Owner);
        }

        foreach (ulong[] known in _identified.Values) Array.Clear(known);
    }

    public bool IsEnemy(EntityId entity, FactionId faction)
    {
        if (entity.Index >= (uint)_used) return false;
        ref readonly Target target = ref _targets[entity.Index];
        return target.Generation == entity.Generation && target.Faction != faction.Value;
    }

    /// <summary>Whether a sensor of this side could find the entity if nothing stood in between.</summary>
    public bool IsSeenBy(FactionId faction, EntityId entity, in Sight sight, bool visual, out Vector3 position)
    {
        position = default;
        if (entity.Index >= (uint)_used) return false;
        ref readonly Target target = ref _targets[entity.Index];
        if (target.Generation != entity.Generation || entity.Generation == 0 || target.Faction == faction.Value ||
            !(visual ? target.IsVisible : target.IsOnRadar) ||
            target.Mines is { } mines && target.Owner != new PlayerId(faction.Value) && !mines.IsKnownBy(new PlayerId(faction.Value)))
            return false;
        position = target.Position;
        // Two ways to hide do not add up.
        float range = sight.RangeTo(position), distance = Vector3.DistanceSquared(sight.From, position);
        if (sight.HasSector && distance > range * range) return false;
        float hidden = range * target.HiddenFactor;
        if (distance > hidden * hidden && hidden < range) return false;
        return !(target.IsCamouflaged && distance > range * range * CamouflageNets.RangeFactor * CamouflageNets.RangeFactor);
    }

    /// <summary>Whether the side has already found the entity in this tick.</summary>
    public bool IsIdentified(FactionId faction, EntityId entity) =>
        _identified.TryGetValue(faction, out ulong[]? known) && entity.Index >> 6 < (uint)known.Length &&
        (known[entity.Index >> 6] & 1UL << (int)(entity.Index & 63)) != 0;

    public void MarkIdentified(FactionId faction, EntityId entity)
    {
        if (entity.Index >= (uint)_used) return;
        if (!_identified.TryGetValue(faction, out ulong[]? known) || known.Length < _targets.Length / 64 + 1)
        {
            Array.Resize(ref known, _targets.Length / 64 + 1);
            _identified[faction] = known;
        }

        known[entity.Index >> 6] |= 1UL << (int)(entity.Index & 63);
    }
}
