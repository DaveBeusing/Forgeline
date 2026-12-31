using System.Runtime.CompilerServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The values by which units are compared in the menu of a factory.</summary>
/// <param name="GoodAgainst">Names of up to three armed units that it beats most often at equal cost.</param>
/// <param name="WeakAgainst">Names of up to three armed units that beat it most often at equal cost.</param>
public sealed record UnitFacts(UnitGroup Group, float RangeMeters, double FrontArmour, float KilometersPerHour, double Health,
    IReadOnlyList<string> GoodAgainst, IReadOnlyList<string> WeakAgainst)
{
    private const int Names = 3;
    /// <summary>Below this the two units are about even.</summary>
    private const double Clear = .25;
    private static readonly ConditionalWeakTable<MatchRuntimeServices, Dictionary<UnitId, UnitFacts>> Known = new();

    public static UnitFacts Of(MatchRuntimeServices match, UnitDefinition unit)
    {
        Dictionary<UnitId, UnitFacts> table = Known.GetOrCreateValue(match);
        lock (table)
        {
            if (!table.TryGetValue(unit.Id, out UnitFacts? facts)) table.Add(unit.Id, facts = Create(match, unit));
            return facts;
        }
    }

    private static UnitFacts Create(MatchRuntimeServices match, UnitDefinition unit)
    {
        float range = match.ArtilleryWeapons.TryGet(unit.ArtilleryWeaponId, out ArtilleryWeaponDefinition? gun) && gun is not null ? gun.MaximumRangeMeters
            : match.Weapons.TryGet(unit.WeaponId, out WeaponDefinition? weapon) && weapon is not null ? weapon.RangeMeters : 0;
        var units = new Dictionary<string, UnitDefinition>(StringComparer.Ordinal);
        foreach (UnitDefinition other in match.UnitDefinitions.Definitions) units[other.Key] = other;
        var armed = UnitMatchups.Of(unit.Key).Where(entry => units.TryGetValue(entry.Key, out UnitDefinition? other) && other is not null &&
            (other.ArtilleryWeaponId.IsSpecified || HitsGround(other))).ToArray();
        return new(UnitGroups.Of(unit), range, match.Armor.TryGet(unit.ArmorProfileId, out ArmorProfileDefinition? armor) && armor is not null ? armor.Front : 0,
            (unit.Flight is { } flight ? flight.MaximumSpeed : unit.Movement.MaximumSpeed) * 3.6f, unit.MaximumHealth,
            [.. armed.Where(static entry => entry.Value >= Clear).Take(Names).Select(entry => units[entry.Key].DisplayName)],
            // Nobody measured battles between the air and the ground. Every helicopter has to fear air defence.
            unit.IsHelicopter ? [.. match.UnitDefinitions.Definitions.Where(static other => other.Roles.HasFlag(UnitRole.AirDefence)).Take(Names).Select(static other => other.DisplayName)]
                : [.. armed.Reverse().Where(static entry => entry.Value <= -Clear).Take(Names).Select(entry => units[entry.Key].DisplayName)]);

        // It says nothing about a unit that it beats someone who can shoot at aircraft only.
        bool HitsGround(UnitDefinition other) => match.Weapons.TryGet(other.WeaponId, out WeaponDefinition? weapon) && weapon is not null &&
            Enum.GetValues<TargetClass>().Any(target => !TargetClassRules.IsAir(target) && weapon.Effectiveness.CanEngage(target));
    }
}
