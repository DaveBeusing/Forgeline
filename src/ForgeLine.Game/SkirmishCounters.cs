using ForgeLine.Combat;
using ForgeLine.Intelligence;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    /// <summary>What the opponent has identified so far, also when it is out of sight again.</summary>
    private readonly record struct KnownEnemies(int Infantry, int Armor, int Strongpoints)
    {
        /// <summary>Every identified unit that is still remembered, by kind.</summary>
        public SortedDictionary<UnitId, int>? Units { get; init; }
    }

    private KnownEnemies CountKnownEnemies(FactionIntelligenceSnapshot intelligence)
    {
        int infantry = 0, armor = 0, strongpoints = 0;
        var units = new SortedDictionary<UnitId, int>();
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (!contact.IsIdentified) continue;
            if (IsStrongpoint(contact.IdentityKey)) strongpoints++;
            else if (ClassOf(contact.IdentityKey) is { } kind)
            {
                units[new(contact.IdentityKey)] = units.GetValueOrDefault(new(contact.IdentityKey)) + 1;
                if (kind == TargetClass.Infantry) infantry++;
                else if (kind == TargetClass.ArmoredVehicle) armor++;
            }
        }
        return new(infantry, armor, strongpoints) { Units = units };
    }

    // Two machine gun teams belong to every force. Everything else answers what scouts and troops have identified.
    private static int MachineGunTarget(in KnownEnemies enemies) => enemies.Infantry >= 6 ? 3 : 2;
    private static int AntiTankTarget(in KnownEnemies enemies) => Math.Min(3, (enemies.Armor + 1) / 2);
    private static int MortarTarget(in KnownEnemies enemies) => (enemies.Infantry >= 3 || enemies.Strongpoints > 0 ? 1 : 0) + (enemies.Infantry >= 8 || enemies.Strongpoints >= 3 ? 1 : 0);

    private static bool IsStrongpoint(uint identityKey) => identityKey == BattlefieldContactIdentity.WeaponPosition ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.Bunker);

    /// <summary>The class of an identified unit. Buildings and bridges have none.</summary>
    private TargetClass? ClassOf(uint identityKey) => _units.TryGet(new(identityKey), out UnitDefinition? unit) ? unit!.TargetClass : null;
}
