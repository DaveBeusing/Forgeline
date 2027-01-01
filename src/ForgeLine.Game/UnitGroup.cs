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
        return Of(unit.TargetClass, unit.Roles);
    }

    internal static UnitGroup Of(TargetClass target, UnitRole roles) => target switch
    {
        TargetClass.Drone => UnitGroup.Drone,
        TargetClass.Helicopter => UnitGroup.Helicopter,
        TargetClass.Aircraft => UnitGroup.Aircraft,
        _ when roles.Has(UnitRole.Infantry) => UnitGroup.Infantry,
        _ when roles.Has(UnitRole.AirDefence) => UnitGroup.AirDefence,
        _ when roles.Has(UnitRole.BattleTank | UnitRole.Artillery) => UnitGroup.Tank,
        _ when roles.Has(UnitRole.Truck | UnitRole.TroopTruck) => UnitGroup.Transport,
        _ when roles.Has(UnitRole.TroopCarrier) && target == TargetClass.ArmoredVehicle => UnitGroup.Transport,
        _ => UnitGroup.LightVehicle
    };
}
