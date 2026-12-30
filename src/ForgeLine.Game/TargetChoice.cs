using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>Whom a unit takes first when its weapon knows several groups of valuable targets.</summary>
public enum TargetChoice : byte
{
    /// <summary>The order of the weapon.</summary>
    CrewsFirst = 0,
    /// <summary>The order of the weapon from its end.</summary>
    SpecialistsFirst = 1,
    /// <summary>No group counts more than another. The nearest enemy comes first.</summary>
    Nearest = 2
}

/// <summary>What the player chose. A unit without it follows its weapon.</summary>
public readonly record struct TargetChoiceState(TargetChoice Choice);

public static class TargetPreference
{
    public static TargetChoice ChoiceOf(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out TargetChoiceState state) ? state.Choice : TargetChoice.CrewsFirst;
    }

    /// <summary>0 for targets of no group. The higher the rank, the earlier the target is taken.</summary>
    internal static int RankOf(EntityRegistry entities, WeaponDefinition weapon, TargetChoice choice, EntityId target)
    {
        if (weapon.PreferredTargets is not { Count: > 0 } groups || choice == TargetChoice.Nearest ||
            !entities.TryGetComponent(target, out UnitIdentity identity)) return 0;
        for (int index = 0; index < groups.Count; index++)
            if (identity.Roles.Has(groups[index])) return choice == TargetChoice.SpecialistsFirst ? index + 1 : groups.Count - index;
        return 0;
    }

    /// <summary>Whether distance alone decides, because the player wants it so.</summary>
    internal static bool TakesNearest(WeaponDefinition weapon, TargetChoice choice) =>
        choice == TargetChoice.Nearest && weapon.PreferredTargets is { Count: > 0 };
}
