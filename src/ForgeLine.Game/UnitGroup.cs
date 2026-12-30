using ForgeLine.Combat;

namespace ForgeLine.Game;

/// <summary>What a unit is for, in the order of every list. Menus, the queue filter and the count of the selection share these groups.</summary>
public enum UnitGroup : byte
{
    Infantry = 0,
    LightVehicle = 1,
    /// <summary>Tanks and guns that fight from behind their armour.</summary>
    Tank = 2,
    /// <summary>Carriers of squads, goods and supplies.</summary>
    Transport = 3,
    AirDefence = 4,
    Drone = 5,
    Helicopter = 6,
    Aircraft = 7
}

public static class UnitGroups
{
    public const int Count = 8;

    /// <summary>Follows from the content, so a new unit needs no entry of its own.</summary>
    public static UnitGroup Of(UnitDefinition unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit.TargetClass switch
        {
            TargetClass.Drone => UnitGroup.Drone,
            TargetClass.Helicopter => UnitGroup.Helicopter,
            TargetClass.Aircraft => UnitGroup.Aircraft,
            _ when unit.Roles.Has(UnitRole.Infantry) => UnitGroup.Infantry,
            _ when unit.Roles.Has(UnitRole.AirDefence) => UnitGroup.AirDefence,
            _ when unit.Roles.Has(UnitRole.BattleTank | UnitRole.Artillery) => UnitGroup.Tank,
            _ when unit.Roles.Has(UnitRole.Truck | UnitRole.TroopTruck) => UnitGroup.Transport,
            _ when unit.Roles.Has(UnitRole.TroopCarrier) && unit.TargetClass == TargetClass.ArmoredVehicle => UnitGroup.Transport,
            _ => UnitGroup.LightVehicle
        };
    }
}
