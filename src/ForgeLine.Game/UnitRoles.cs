using ForgeLine.Combat;

namespace ForgeLine.Game;

/// <summary>Answers for the units of the game when a rule knows only their ID. An entity carries the same facts in <see cref="UnitIdentity"/>.</summary>
public static class UnitRoles
{
    private static readonly (UnitRole Roles, byte Soldiers)[] Known = Create();

    public static UnitRole Of(UnitId unit) => unit.Value < Known.Length ? Known[unit.Value].Roles : UnitRole.None;

    /// <summary>Soldiers of a full squad, or 0 for vehicles.</summary>
    public static byte SoldiersOf(UnitId unit) => unit.Value < Known.Length ? Known[unit.Value].Soldiers : (byte)0;

    /// <summary>Whether the unit has at least one of the roles.</summary>
    public static bool Has(this UnitRole roles, UnitRole any) => (roles & any) != 0;

    public static bool IsInfantry(UnitId unit) => Of(unit).Has(UnitRole.Infantry);

    private static (UnitRole, byte)[] Create()
    {
        UnitDefinition[] units = [.. DirectorateContent.CreateUnitCatalog().Definitions];
        var known = new (UnitRole, byte)[units.Max(static unit => unit.Id.Value) + 1];
        foreach (UnitDefinition unit in units) known[unit.Id.Value] = (unit.Roles, unit.Soldiers);
        return known;
    }
}
