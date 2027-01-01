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
            if (!table.TryGetValue(unit.Id, out UnitFacts? facts)) table.Add(unit.Id, facts = Create(new(match.UnitDefinitions, match.Weapons, match.ArtilleryWeapons, match.Armor), unit));
            return facts;
        }
    }

    /// <summary>The values outside of a match, from the content of the game.</summary>
    public static UnitFacts Of(UnitDefinition unit) => ShippedFacts.GetOrAdd(unit.Id, static (_, unit) => Create(Shipped.Value, unit), unit);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<UnitId, UnitFacts> ShippedFacts = new();

    private sealed record Content(UnitDefinitionCatalog UnitDefinitions, WeaponCatalog Weapons, ArtilleryWeaponCatalog ArtilleryWeapons, ArmorCatalog Armor);

    private static readonly Lazy<Content> Shipped = new(static () => new(DirectorateContent.CreateUnitCatalog(), DirectorateContent.CreateWeaponCatalog(),
        DirectorateContent.CreateArtilleryWeaponCatalog(), DirectorateContent.CreateArmorCatalog()));

    private static UnitFacts Create(Content match, UnitDefinition unit)
    {
        float range = match.ArtilleryWeapons.TryGet(unit.ArtilleryWeaponId, out ArtilleryWeaponDefinition? gun) && gun is not null ? gun.MaximumRangeMeters
            : match.Weapons.TryGet(unit.WeaponId, out WeaponDefinition? weapon) && weapon is not null ? weapon.RangeMeters : 0;
        var units = new Dictionary<string, UnitDefinition>(StringComparer.Ordinal);
        foreach (UnitDefinition other in match.UnitDefinitions.Definitions) units[other.Key] = other;
        var armed = UnitMatchups.Of(unit.Key).Where(entry => units.TryGetValue(entry.Key, out UnitDefinition? other) && other is not null &&
            (other.ArtilleryWeaponId.IsSpecified || HitsGround(other))).ToArray();
        return new(UnitGroups.Of(unit), range, match.Armor.TryGet(unit.ArmorProfileId, out ArmorProfileDefinition? armor) && armor is not null ? armor.Front : 0,
            (unit.Flight is { } flight ? flight.MaximumSpeed : unit.Movement.MaximumSpeed) * 3.6f, unit.MaximumHealth,
            // Nobody measured battles between the air and the ground. Air defence is there for aircraft, and everything that flies has to fear it.
            unit.Roles.Has(UnitRole.AirDefence) ? [.. match.UnitDefinitions.Definitions.Where(Reaches).OrderByDescending(static other => other.Costs.Sum(static cost => cost.Quantity)).Take(Names).Select(static other => other.DisplayName)]
                : [.. armed.Where(static entry => entry.Value >= Clear).Take(Names).Select(entry => units[entry.Key].DisplayName)],
            TargetClassRules.IsAir(unit.TargetClass) ? [.. match.UnitDefinitions.Definitions.Where(static other => other.Roles.HasFlag(UnitRole.AirDefence)).Take(Names).Select(static other => other.DisplayName)]
                : [.. armed.Reverse().Where(static entry => entry.Value <= -Clear).Take(Names).Select(entry => units[entry.Key].DisplayName)]);

        bool Reaches(UnitDefinition other) => TargetClassRules.IsAir(other.TargetClass) &&
            match.Weapons.TryGet(unit.WeaponId, out WeaponDefinition? weapon) && weapon is not null && weapon.Effectiveness.CanEngage(other.TargetClass);

        // It says nothing about a unit that it beats someone who can shoot at aircraft only.
        bool HitsGround(UnitDefinition other) => match.Weapons.TryGet(other.WeaponId, out WeaponDefinition? weapon) && weapon is not null &&
            Enum.GetValues<TargetClass>().Any(target => !TargetClassRules.IsAir(target) && weapon.Effectiveness.CanEngage(target));
    }
}
