using System.Collections.Frozen;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>A unit that can shoot at the air. An enemy one is where it was last identified.</summary>
public readonly record struct StrategicAirDefenceReadModel(
    Vector3 WorldPosition, float RangeMeters, bool IsHostile, bool IsCurrent);

/// <summary>
/// The own air defence and what the own side knows of the enemy's. It also remembers which places it has seen empty,
/// because a unit that was destroyed or drove away otherwise stays a contact for the rest of the match.
/// </summary>
internal sealed class KnownAirDefence
{
    /// <summary>Until then a unit may only be between two looks of a sensor.</summary>
    internal const int FreshSeconds = 2;

    private static readonly FrozenDictionary<uint, float> Ranges = CreateRanges();
    private readonly Dictionary<IntelligenceContactKey, SimulationTick> _gone = [];

    /// <summary>Notes which last places are in sight without the enemy. Runs in every tick, also without the overlay.</summary>
    public void Observe(FactionIntelligenceSnapshot intelligence, Func<Vector3, bool> sees, int ticksPerSecond)
    {
        for (int index = 0; index < intelligence.Contacts.Count; index++)
        {
            IntelligenceContact contact = intelligence.Contacts[index];
            if (contact.IsCurrent || !Ranges.ContainsKey(contact.IdentityKey) || contact.LastSeenTick > intelligence.Tick) continue;
            if (intelligence.Tick.Value - contact.LastSeenTick.Value > (ulong)(FreshSeconds * ticksPerSecond) && sees(contact.LastKnownPosition))
                _gone[contact.ContactKey] = contact.LastSeenTick;
        }
    }

    /// <summary>Copies only own units and identified enemies.</summary>
    public StrategicAirDefenceReadModel[] Capture(EntityRegistry entities, PlayerId player, FactionIntelligenceSnapshot? intelligence)
    {
        var rows = new List<StrategicAirDefenceReadModel>();
        foreach (EntityId entity in entities.Query<UnitIdentity>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == player &&
                Ranges.TryGetValue(entities.GetComponent<UnitIdentity>(entity).UnitId.Value, out float range) &&
                entities.TryGetComponent(entity, out WorldTransform transform))
                rows.Add(new(transform.Position, range, IsHostile: false, IsCurrent: true));
        }
        if (intelligence is null) return [.. rows];
        for (int index = 0; index < intelligence.Contacts.Count; index++)
        {
            IntelligenceContact contact = intelligence.Contacts[index];
            if (contact.IsIdentified && Ranges.TryGetValue(contact.IdentityKey, out float range) &&
                !(_gone.TryGetValue(contact.ContactKey, out SimulationTick seen) && seen == contact.LastSeenTick))
                rows.Add(new(contact.LastKnownPosition, range, IsHostile: true, contact.IsCurrent));
        }
        return [.. rows];
    }

    private static FrozenDictionary<uint, float> CreateRanges()
    {
        WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
        return DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit => unit.HasDirectWeapon)
            .Select(unit => (unit.Id.Value, Weapon: weapons.GetRequired(unit.WeaponId)))
            .Where(static unit => (unit.Weapon.Effectiveness.ValidTargets & TargetClassMask.Air) != 0)
            .ToFrozenDictionary(static unit => unit.Value, static unit => unit.Weapon.RangeMeters);
    }
}
