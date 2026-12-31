namespace ForgeLine.Combat;

/// <summary>What a unit is there for. Rules ask for a role, so that a new unit takes part in them without a change to the rule.</summary>
[Flags]
public enum UnitRole : uint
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
    /// <summary>Carries squads far behind the front and is offered to every group nearby.</summary>
    TroopTruck = 1 << 13,
    /// <summary>Breaks the radio links of drones.</summary>
    Jammer = 1 << 14,
    /// <summary>A light vehicle that destroys armour from far away and then leaves.</summary>
    TankHunter = 1 << 15,
    /// <summary>Hovers, burns fuel and needs a pad.</summary>
    Helicopter = 1 << 16,
    /// <summary>Cannot hover and needs a runway.</summary>
    Aircraft = 1 << 17,

    /// <summary>Watches from a hidden place on foot and marks targets for the guns.</summary>
    Observer = 1 << 20,
    /// <summary>Hits single soldiers from far away.</summary>
    Marksman = 1 << 21,
    /// <summary>Line infantry for houses, trenches and bunkers.</summary>
    CloseAssault = 1 << 22,
    /// <summary>Fast vehicles that hit supply behind the front.</summary>
    Raider = 1 << 23,
    /// <summary>The heaviest armour, made to break strong defences.</summary>
    Breacher = 1 << 24,

    /// <summary>Trucks follow the routes of the logistics network.</summary>
    Truck = CargoTruck | SupplyTruck
}
