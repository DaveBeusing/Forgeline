namespace ForgeLine.Game;

/// <summary>What the identity of an identified contact says about it. Contacts without an identity are zero.</summary>
public static class BattlefieldContactIdentity
{
    public static uint WeaponPosition { get; } = BuildingConstructionSystem.IdentityKeyOf(BuildingIds.WeaponPosition);
    public static uint AirDefencePosition { get; } = BuildingConstructionSystem.IdentityKeyOf(BuildingIds.AirDefencePosition);

    /// <summary>Field defences that fire on their own.</summary>
    public static bool IsGunPosition(uint identityKey) => identityKey == WeaponPosition || identityKey == AirDefencePosition;

    /// <summary>Bridges, trenches and walls. They do not show that anybody is there.</summary>
    public static bool IsScenery(uint identityKey) => SkirmishOpponentSystem.IsIgnoredIdentity(identityKey);

    public static bool IsBuilding(uint identityKey) =>
        (identityKey & 0x8000_0000u) != 0 || CentralDivideStartingBaseFactory.IsCommandCoreIdentity(identityKey);

    /// <summary>The building type of an identified contact. Bridges have none.</summary>
    public static bool TryGetBuilding(uint identityKey, out BuildingId building)
    {
        building = CentralDivideStartingBaseFactory.IsCommandCoreIdentity(identityKey) ? BuildingIds.CommandCore :
            identityKey is BridgeCombat.IdentityKey or SupplyCrate.IdentityKey ? default : new(identityKey & 0x7fff_ffffu);
        return IsBuilding(identityKey);
    }
}
