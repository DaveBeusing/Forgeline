namespace ForgeLine.Game;

/// <summary>What a unit is there for. Rules ask for a role, so that a new unit takes part in them without a change to the rule.</summary>
[Flags]
public enum UnitRole : ushort
{
    None = 0,
    /// <summary>Soldiers on foot. They are drawn, hidden and treated differently from vehicles.</summary>
    Infantry = 1 << 0,
    /// <summary>Squads that hold ground, enter buildings and carry an assault.</summary>
    LineInfantry = 1 << 1,
    /// <summary>A small crew around one heavy weapon.</summary>
    SupportWeapon = 1 << 2,
    Engineer = 1 << 3,
    Medic = 1 << 4,
    Scout = 1 << 5,
    BattleTank = 1 << 6,
    /// <summary>Vehicles with a gun for fire missions. A mortar team is a support weapon.</summary>
    Artillery = 1 << 7,
    TroopCarrier = 1 << 8,
    /// <summary>Hauls goods between buildings.</summary>
    CargoTruck = 1 << 9,
    /// <summary>Brings fuel and ammunition to units.</summary>
    SupplyTruck = 1 << 10,
    AirDefence = 1 << 11,
    /// <summary>Belongs to a team. It is no unit of its own in the statistics.</summary>
    Drone = 1 << 12,
    Jammer = 1 << 14,
    /// <summary>Hovers, burns fuel and needs a pad.</summary>
    Helicopter = 1 << 15,

    /// <summary>Trucks follow the routes of the logistics network.</summary>
    Truck = CargoTruck | SupplyTruck
}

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
