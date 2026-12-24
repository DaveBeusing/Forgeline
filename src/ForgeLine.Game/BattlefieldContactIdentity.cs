namespace ForgeLine.Game;

/// <summary>What the identity of an identified contact says about it. Contacts without an identity are zero.</summary>
public static class BattlefieldContactIdentity
{
    public static uint WeaponPosition { get; } = BuildingConstructionSystem.IdentityKeyOf(BuildingIds.WeaponPosition);

    /// <summary>Bridges, trenches and walls. They do not show that anybody is there.</summary>
    public static bool IsScenery(uint identityKey) => SkirmishOpponentSystem.IsIgnoredIdentity(identityKey);

    public static bool IsBuilding(uint identityKey) =>
        (identityKey & 0x8000_0000u) != 0 || CentralDivideStartingBaseFactory.IsCommandCoreIdentity(identityKey);
}
